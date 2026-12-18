using System.Text;
using Zadur.Core.Git;
using Zadur.Core.Model;

namespace Zadur.Core.Books;

public abstract record AdoptionResult
{
    public sealed record Adopted(string Commit) : AdoptionResult;
    public sealed record Conflicts(List<MergeConflict> Items) : AdoptionResult;
    public sealed record NothingNew : AdoptionResult;
}

public sealed record AdoptionState(string Branch, string Name, bool FromServer);

public sealed partial class Book
{
    private string AdoptionMarkerPath => Path.Combine(DirectoryPath, ".git", "STET_ADOPTING");

    public async Task<AdoptionState?> AdoptionInProgressAsync()
    {
        if (await Git.ResolveAsync("MERGE_HEAD") is null)
            return null;

        var marker = File.Exists(AdoptionMarkerPath)
            ? (await File.ReadAllTextAsync(AdoptionMarkerPath, Encoding.UTF8)).Split('\n').FirstOrDefault()?.Trim() ?? "?"
            : "?";

        var fromServer = marker.StartsWith(RemoteName + "/", StringComparison.Ordinal);
        var name = fromServer ? "Server" : await DisplayNameAsync(marker);
        return new AdoptionState(marker, name, fromServer);
    }

    public async Task<AdoptionResult> AdoptAsync(string branch)
    {
        if (await Git.ResolveAsync("refs/heads/" + branch) is null)
            throw new ExperimentException($"Die Fassung „{branch}“ existiert nicht.");
        return await MergeBranchAsync(branch);
    }

    public async Task<AdoptionResult> MergeWithServerAsync()
    {
        var main = await MainBranchAsync();
        return await MergeBranchAsync($"{RemoteName}/{main}");
    }

    internal async Task<AdoptionResult> MergeBranchAsync(string branch)
    {
        if (await AdoptionInProgressAsync() is not null)
            throw new ExperimentException("Es läuft bereits eine Übernahme.");
        if (await Git.ResolveAsync(branch) is null)
            throw new ExperimentException($"Die Fassung „{branch}“ existiert nicht.");

        var main = await MainBranchAsync();
        if (await CurrentBranchAsync() != main)
            await SwitchToAsync(main);
        else
            await SaveVersionAsync();

        if (await Git.IsAncestorAsync(branch, "HEAD"))
            return new AdoptionResult.NothingNew();

        var mergeBase = await Git.MergeBaseAsync("HEAD", branch);
        await File.WriteAllTextAsync(AdoptionMarkerPath, branch + "\n", Utf8NoBom);

        var identity = await Git.IdentityArgumentsAsync(Manifest.Authors.FirstOrDefault() ?? "Zadur");
        var args = new List<string>(identity) { "merge", "--no-ff", "--no-commit", "--quiet", branch };
        await Git.RunAsync(args, allowedStatus: new HashSet<int> { 0, 1 });

        if (await Git.ResolveAsync("MERGE_HEAD") is null)
        {
            if (File.Exists(AdoptionMarkerPath)) File.Delete(AdoptionMarkerPath);
            throw new GitException(["merge"], 1, "git hat die Übernahme nicht begonnen.");
        }

        await MergeManifestStructurallyAsync(mergeBase, branch);
        await MergeConflictedScenesSeparatelyAsync();

        var conflicts = await CurrentConflictsAsync();
        if (conflicts.Count == 0)
            return new AdoptionResult.Adopted(await FinishAdoptionAsync());

        return new AdoptionResult.Conflicts(conflicts);
    }

    private async Task<Manifest?> ManifestAtAsync(string? revision)
    {
        if (string.IsNullOrEmpty(revision)) return null;
        var bytes = await Git.ShowAsync(Manifest.FileName, revision);
        if (bytes is null) return null;
        try { return Manifest.Parse(Encoding.UTF8.GetString(bytes)); }
        catch { return null; }
    }

    private async Task MergeManifestStructurallyAsync(string? mergeBase, string branch)
    {
        var b = await ManifestAtAsync(mergeBase);
        var o = await ManifestAtAsync("HEAD");
        var t = await ManifestAtAsync(branch);
        if (o is null || t is null) return;

        if (!o.Equals(b) && !t.Equals(b))
        {
            var merged = ManifestMerger.Merge(b, o, t);
            var target = Path.Combine(DirectoryPath, Manifest.FileName);
            await File.WriteAllTextAsync(target, merged.ToYaml(), Utf8NoBom);
            await Git.RunAsync(["add", "--", Manifest.FileName]);
        }
        Reload();
    }

    private async Task MergeConflictedScenesSeparatelyAsync()
    {
        foreach (var conflict in await CurrentConflictsAsync())
        {
            if (conflict.Kind is not MergeConflictKind.Text || conflict.SceneId is not { } id)
                continue;

            async Task<SceneFile?> StageAsync(int n)
            {
                var bytes = await Git.ShowAsync(conflict.Path, $":{n}");
                return bytes is null ? null : SceneFile.Parse(id, Encoding.UTF8.GetString(bytes));
            }

            var ours = await StageAsync(2);
            var theirs = await StageAsync(3);
            if (ours is null || theirs is null) continue;

            var @base = await StageAsync(1);
            if (@base is null && (ours.Title ?? theirs.Title) is { } title)
                @base = await PreZadurBaseSceneAsync(title, id);

            var (merged, bothChangedProse) = SceneMerger.MergingParts(@base, ours, theirs);
            var clean = true;
            if (bothChangedProse)
                (merged.Body, clean) = await MergeTextThreeWayAsync(@base?.Body ?? string.Empty, ours.Body, theirs.Body);

            var target = Path.Combine(DirectoryPath, conflict.Path.Replace('/', Path.DirectorySeparatorChar));
            await File.WriteAllTextAsync(target, merged.Serialized(), Utf8NoBom);
            if (clean)
                await Git.RunAsync(["add", "--", conflict.Path]);
        }
    }

    private async Task<SceneFile?> PreZadurBaseSceneAsync(string title, string id)
    {
        var mergeBase = await Git.MergeBaseAsync("HEAD", "MERGE_HEAD");
        if (mergeBase is null) return null;

        var lsRes = await Git.RunAsync(["ls-tree", "-r", "-z", "--name-only", mergeBase], allowedStatus: new HashSet<int> { 0, 128 });
        if (lsRes.ExitCode != 0) return null;

        var wanted = (title + ".md").Normalize(NormalizationForm.FormC);
        var matches = lsRes.Text
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => string.Equals(Path.GetFileName(p).Normalize(NormalizationForm.FormC), wanted, StringComparison.Ordinal))
            .ToList();

        if (matches.Count != 1) return null;
        var bytes = await Git.ShowAsync(matches[0], mergeBase);
        return bytes is null ? null : SceneFile.Parse(id, Encoding.UTF8.GetString(bytes));
    }

    private async Task<(string Text, bool Clean)> MergeTextThreeWayAsync(string @base, string ours, string theirs)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"zadur-merge-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var fOurs = Path.Combine(tempDir, "ours");
            var fBase = Path.Combine(tempDir, "base");
            var fTheirs = Path.Combine(tempDir, "theirs");
            await File.WriteAllTextAsync(fOurs, ours, Utf8NoBom);
            await File.WriteAllTextAsync(fBase, @base, Utf8NoBom);
            await File.WriteAllTextAsync(fTheirs, theirs, Utf8NoBom);

            var allowed = new HashSet<int>(Enumerable.Range(0, 128));
            var res = await Git.RunAsync(
                ["merge-file", "-p", "-L", "Hauptfassung", "-L", "Ursprung", "-L", "Experiment", fOurs, fBase, fTheirs],
                allowedStatus: allowed);
            return (res.Text, res.ExitCode == 0);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    public async Task<List<MergeConflict>> CurrentConflictsAsync()
    {
        var res = await Git.RunAsync(["status", "--porcelain=v2", "-z", "--ignore-submodules=all"]);
        var conflicts = new List<MergeConflict>();

        foreach (var rec in res.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!rec.StartsWith("u ", StringComparison.Ordinal)) continue;
            var fields = rec.Split(' ', 11);
            if (fields.Length != 11) continue;
            var xy = fields[1];
            var path = fields[10];

            switch (xy)
            {
                case "DU":
                    conflicts.Add(new MergeConflict(path, new MergeConflictKind.DeletedInMain()));
                    break;
                case "UD":
                    conflicts.Add(new MergeConflict(path, new MergeConflictKind.DeletedInExperiment()));
                    break;
                case "DD":
                    await Git.RunAsync(["rm", "--quiet", "--cached", "--ignore-unmatch", "--", path]);
                    break;
                default:
                {
                    var fullPath = Path.Combine(DirectoryPath, path.Replace('/', Path.DirectorySeparatorChar));
                    var text = File.Exists(fullPath) ? await File.ReadAllTextAsync(fullPath, Encoding.UTF8) : null;
                    var segs = text is not null ? ConflictSegment.Parse(text) : null;
                    conflicts.Add(segs is not null
                        ? new MergeConflict(path, new MergeConflictKind.Text(segs))
                        : new MergeConflict(path, new MergeConflictKind.Whole()));
                    break;
                }
            }
        }

        return conflicts.OrderBy(c => c.Path, StringComparer.Ordinal).ToList();
    }

    public async Task ResolveConflictAsync(string path, ConflictResolution resolution)
    {
        var full = Path.Combine(DirectoryPath, path.Replace('/', Path.DirectorySeparatorChar));
        switch (resolution)
        {
            case ConflictResolution.ResolvedText rt:
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllTextAsync(full, rt.Text, Utf8NoBom);
                await Git.RunAsync(["add", "--", path]);
                break;

            case ConflictResolution.Keep:
                await Git.RunAsync(["add", "--", path]);
                var probe = new MergeConflict(path, new MergeConflictKind.Whole());
                if (probe.SceneId is { } sid && !Manifest.HasText(sid) && await AdoptionInProgressAsync() is { } state)
                {
                    var ours = await ManifestAtAsync("HEAD");
                    var theirs = await ManifestAtAsync(state.Branch);
                    UpdateManifest(m => m.PutBack(sid, ours, theirs));
                    await Git.RunAsync(["add", "--", Manifest.FileName]);
                }
                break;

            case ConflictResolution.Delete:
                await Git.RunAsync(["rm", "--quiet", "--force", "--", path]);
                break;

            case ConflictResolution.Main:
                await Git.RunAsync(["checkout", "--ours", "--", path]);
                await Git.RunAsync(["add", "--", path]);
                break;

            case ConflictResolution.Experiment:
                await Git.RunAsync(["checkout", "--theirs", "--", path]);
                await Git.RunAsync(["add", "--", path]);
                break;
        }
    }

    public async Task<string> FinishAdoptionAsync()
    {
        var info = await AdoptionInProgressAsync()
            ?? throw new ExperimentException("Es läuft keine Übernahme.");
        if ((await CurrentConflictsAsync()).Count > 0)
            throw new ExperimentException("Es sind noch ungelöste Konflikte vorhanden.");

        Reload();
        var missing = Manifest.SceneIds.Concat(Manifest.PageSceneIds)
            .Where(id => !File.Exists(GetScenePath(id)))
            .ToList();
        if (missing.Count > 0)
            UpdateManifest(m => { foreach (var id in missing) m.RemoveScene(id); });

        var tip = await Git.ResolveAsync("MERGE_HEAD") ?? string.Empty;
        var msg = info.FromServer
            ? VersionMessage.Merged(info.Branch, tip, TotalWords())
            : VersionMessage.Adopted(info.Name, info.Branch, tip, TotalWords());

        var identity = await Git.IdentityArgumentsAsync(Manifest.Authors.FirstOrDefault() ?? "Zadur");
        await Git.RunAsync(["add", "--all"]);
        var commitArgs = new List<string>(identity) { "commit", "--quiet", "--file=-" };
        await Git.RunAsync(commitArgs, input: Utf8NoBom.GetBytes(msg));

        if (File.Exists(AdoptionMarkerPath)) File.Delete(AdoptionMarkerPath);
        Reload();
        return await Git.HeadCommitAsync() ?? string.Empty;
    }

    public async Task AbortAdoptionAsync()
    {
        if (await Git.ResolveAsync("MERGE_HEAD") is not null)
            await Git.RunAsync(["merge", "--abort"]);
        if (File.Exists(AdoptionMarkerPath)) File.Delete(AdoptionMarkerPath);
        Reload();
    }

    public async Task<SaveResult?> AdoptScenesAsync(IReadOnlyList<string> sceneIds, string branch)
    {
        if (await AdoptionInProgressAsync() is not null)
            throw new ExperimentException("Es läuft bereits eine Übernahme.");

        var main = await MainBranchAsync();
        if (await CurrentBranchAsync() != main)
            await SwitchToAsync(main);
        else
            await SaveVersionAsync();

        var plan = await Versions.ScenesToAdoptAsync(sceneIds, branch);
        foreach (var (id, data) in plan.Scenes)
        {
            await File.WriteAllBytesAsync(GetScenePath(id), data);
            if (!Manifest.HasText(id))
                UpdateManifest(m => m.Place(id, plan.Structure));
        }

        return await SaveVersionAsync(customSubject: plan.Subject, extraTrailers: plan.Trailers);
    }
}
