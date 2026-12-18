using System.Text;
using Zadur.Core.Crypto;
using Zadur.Core.Model;

namespace Zadur.Core.Git;

public sealed class ExperimentException(string message) : Exception(message);

public sealed record SceneVersion(GitCommit Commit, string Path, bool IsSnapshot)
{
    public string Id => Commit.Hash + (IsSnapshot ? "-s" : "");
}

public sealed record Experiment(
    string Branch,
    string Name,
    bool IsShelved,
    string Tip,
    DateTimeOffset LastChange,
    int Ahead,
    int Behind,
    bool IsZadurBook)
{
    public string Id => Branch;
    public bool IsAdopted => Ahead == 0 && Behind > 0;
}

public sealed record Milestone(string Tag, string Name, string? Note, string Commit, DateTimeOffset Date)
{
    public string Id => Tag;
    public bool IsExport => Tag.StartsWith(BookVersions.ExportTagPrefix, StringComparison.Ordinal);
}

public enum SceneChangeKind { Added, Edited, Removed }

public sealed record SceneChange(string Id, string Title, SceneChangeKind Kind, int WordsDelta);

public sealed record ExperimentChanges(
    List<SceneChange> Scenes,
    bool StructureChanged,
    List<string> OtherFiles,
    int MainChangedScenes)
{
    public bool IsEmpty => Scenes.Count == 0 && !StructureChanged && OtherFiles.Count == 0;
}

public enum BranchRelationKind { Same, Ahead, Behind, Diverged }

public sealed record BranchRelation(BranchRelationKind Kind, int Count = 0);

public sealed record ExperimentSyncResult(List<string> Updated, List<string> Warnings, bool MovedCurrent);

public sealed record ScenesToAdopt(
    List<(string Id, byte[] Data)> Scenes,
    Manifest? Structure,
    string Subject,
    List<string> Trailers);

public sealed class BookVersions(IGitEngine engine)
{
    public const string ExperimentPrefix = "experiments/";
    public const string ShelvedPrefix = "shelved/";
    public const string MilestonePrefix = "milestone/";
    public const string ExportTagPrefix = "export/";

    public static readonly IReadOnlyList<string> SyncedNotes =
    [
        "refs/notes/commits",
        BookStamps.NotesRef,
        BookStamps.LegacyNotesRef
    ];

    public async Task<string> MainBranchAsync()
    {
        if (await engine.ResolveAsync("refs/heads/main") is not null) return "main";
        if (await engine.ResolveAsync("refs/heads/master") is not null) return "master";
        return await engine.CurrentBranchAsync() ?? "main";
    }

    public async Task<string> DisplayNameAsync(string branch)
    {
        if (branch == await MainBranchAsync()) return "Hauptfassung";
        var desc = await engine.BranchDescriptionAsync(branch);
        if (!string.IsNullOrWhiteSpace(desc)) return desc;

        var stripped = branch;
        if (stripped.StartsWith(ExperimentPrefix, StringComparison.Ordinal))
            stripped = stripped[ExperimentPrefix.Length..];
        else if (stripped.StartsWith(ShelvedPrefix, StringComparison.Ordinal))
            stripped = stripped[ShelvedPrefix.Length..];
        return stripped.Replace('-', ' ');
    }

    public async Task<string?> SnapshotAsync(string device, string fallbackName)
    {
        var head = await engine.ResolveAsync("HEAD");
        if (head is null) return null;

        var tree = await engine.WorkingTreeAsync();
        if (tree == await engine.ResolveAsync("HEAD^{tree}"))
            return null;

        var snapRef = Snapshots.Ref(device);
        var prevSnap = await engine.ResolveAsync(snapRef);
        if (prevSnap is not null && tree == await engine.ResolveAsync(snapRef + "^{tree}"))
            return null;

        var parent = prevSnap is not null && await engine.IsAncestorAsync(head, prevSnap) ? prevSnap : head;
        var commit = await engine.CommitTreeAsync(tree, [parent], Snapshots.Message(device), fallbackName);
        await engine.SetReferenceAsync(snapRef, commit);
        return commit;
    }

    public async Task<List<SceneVersion>> HistoryOfSceneAsync(string sceneId, string? device = null, int? limit = null)
    {
        var scenePath = $"{SceneFile.Folder}/{sceneId}.md";
        var versions = (await engine.LogAsync(["HEAD"], path: scenePath, followRenames: true, limit: limit))
            .Select(c => new SceneVersion(c, c.Path ?? scenePath, IsSnapshot: false))
            .ToList();

        if (string.IsNullOrEmpty(device))
            return versions;

        var snapRef = Snapshots.Ref(device);
        if (await engine.ResolveAsync(snapRef) is null)
            return versions;

        var snaps = (await engine.LogAsync([snapRef], hiding: "HEAD", path: scenePath, followRenames: false, limit: limit))
            .Select(c => new SceneVersion(c, c.Path ?? scenePath, IsSnapshot: true))
            .ToList();

        // Interleave newest-first; on equal timestamp, snapshot comes BEFORE version
        var merged = new List<SceneVersion>(versions.Count + snaps.Count);
        int vi = 0, si = 0;
        while (vi < versions.Count && si < snaps.Count)
        {
            if (versions[vi].Commit.Date > snaps[si].Commit.Date)
                merged.Add(versions[vi++]);
            else
                merged.Add(snaps[si++]);
        }
        while (vi < versions.Count) merged.Add(versions[vi++]);
        while (si < snaps.Count) merged.Add(snaps[si++]);
        return merged;
    }

    public async Task<SceneVersion?> VersionOfSceneAtAsync(string sceneId, string revision)
    {
        var scenePath = $"{SceneFile.Folder}/{sceneId}.md";
        var commits = await engine.LogAsync([revision], path: scenePath, followRenames: true, limit: 1);
        if (commits.Count == 0) return null;
        return new SceneVersion(commits[0], commits[0].Path ?? scenePath, IsSnapshot: false);
    }

    public async Task<string?> TextOfAsync(SceneVersion version)
    {
        var bytes = await engine.ShowAsync(version.Path, version.Commit.Hash);
        if (bytes is null) return null;
        var parsed = SceneFile.Parse(string.Empty, Encoding.UTF8.GetString(bytes));
        return parsed.Body;
    }

    public async Task<WritingStats> WritingStatsAsync(string? wordCountsBookDir = null)
    {
        var head = await engine.ResolveAsync("HEAD");
        if (head is null) return WritingStats.Empty;

        var refs = await engine.ReferencesUnderAsync("refs/heads/");
        var revs = refs.Concat(["HEAD"]).Distinct(StringComparer.Ordinal).ToList();
        var allCommits = await engine.LogAsync(revs);
        if (allCommits.Count == 0) return WritingStats.Empty;

        var byHash = allCommits.ToDictionary(c => c.Hash, StringComparer.Ordinal);
        var cache = wordCountsBookDir is not null
            ? WritingStats.LoadWordCounts(wordCountsBookDir)
            : new Dictionary<string, int>(StringComparer.Ordinal);
        var cacheDirty = false;

        async Task<int> WordsAtAsync(string commitHash)
        {
            if (byHash.TryGetValue(commitHash, out var c) &&
                c.Trailers.TryGetValue("Words", out var wStr) &&
                int.TryParse(wStr, out var wVal))
            {
                return wVal;
            }
            if (cache.TryGetValue(commitHash, out var cached))
                return cached;

            var counted = await WordsInTreeAsync(commitHash);
            cache[commitHash] = counted;
            cacheDirty = true;
            return counted;
        }

        // Daily activity across all branches (non-merge commits only so merges don't double-count)
        var daysMap = new Dictionary<DateOnly, (int Words, int Minutes, int Versions)>();
        foreach (var c in allCommits)
        {
            if (c.Parents.Count > 1) continue;

            int delta;
            if (c.Trailers.TryGetValue("Words-Delta", out var dStr) && int.TryParse(dStr, out var dVal))
            {
                delta = dVal;
            }
            else
            {
                var curWords = await WordsAtAsync(c.Hash);
                var prevWords = c.Parents.Count > 0 ? await WordsAtAsync(c.Parents[0]) : 0;
                delta = curWords - prevWords;
            }

            var mins = 0;
            if ((c.Trailers.TryGetValue("Active-Minutes", out var mStr) || c.Trailers.TryGetValue("Minutes", out mStr)) &&
                int.TryParse(mStr, out var mVal))
            {
                mins = Math.Max(0, mVal);
            }

            var day = DateOnly.FromDateTime(c.Date.LocalDateTime);
            var existing = daysMap.GetValueOrDefault(day);
            daysMap[day] = (existing.Words + delta, existing.Minutes + mins, existing.Versions + 1);
        }

        // Growth curve along first-parent chain from HEAD
        var chain = new List<GitCommit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cur = head;
        while (cur is not null && seen.Add(cur) && byHash.TryGetValue(cur, out var commit))
        {
            chain.Add(commit);
            cur = commit.Parents.Count > 0 ? commit.Parents[0] : null;
        }
        chain.Reverse();

        var points = new List<(int Index, StatsPoint Point)>(chain.Count);
        for (var i = 0; i < chain.Count; i++)
        {
            var c = chain[i];
            var w = await WordsAtAsync(c.Hash);
            points.Add((i, new StatsPoint(c.Hash, c.Date, w)));
        }

        if (cacheDirty && wordCountsBookDir is not null)
            WritingStats.SaveWordCounts(wordCountsBookDir, cache);

        var sortedPoints = points
            .OrderBy(p => p.Point.Date)
            .ThenBy(p => p.Index)
            .Select(p => p.Point)
            .ToList();

        var sortedDays = daysMap
            .OrderBy(kv => kv.Key)
            .Select(kv => new StatsDay(kv.Key, kv.Value.Words, kv.Value.Minutes, kv.Value.Versions))
            .ToList();

        return new WritingStats(sortedPoints, sortedDays);
    }

    internal async Task<int> WordsInTreeAsync(string commit)
    {
        var files = await engine.FilesAtAsync(commit);
        var mdPaths = files.Keys
            .Where(p => p.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (mdPaths.Count == 0) return 0;

        List<string> chosen;
        var inScenes = mdPaths.Where(p => p.StartsWith(SceneFile.Folder + "/", StringComparison.Ordinal)).ToList();
        if (inScenes.Count > 0)
        {
            chosen = inScenes;
        }
        else
        {
            var grouped = mdPaths
                .Where(p => !p.StartsWith("wiki", StringComparison.OrdinalIgnoreCase) &&
                            !p.StartsWith("feedback", StringComparison.OrdinalIgnoreCase))
                .GroupBy(p =>
                {
                    var slash = p.LastIndexOf('/');
                    return slash < 0 ? string.Empty : p[..slash];
                })
                .ToList();

            var subGroups = grouped.Where(g => !string.IsNullOrEmpty(g.Key)).ToList();
            var pool = subGroups.Count > 0 ? subGroups : grouped;
            chosen = pool
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .FirstOrDefault()?.ToList() ?? [];
        }

        if (chosen.Count == 0) return 0;
        var oids = chosen.Select(p => files[p]).Distinct().ToList();
        var blobs = await engine.BlobsAsync(oids);
        var total = 0;
        foreach (var p in chosen)
        {
            if (blobs.TryGetValue(files[p], out var data))
            {
                var scene = SceneFile.Parse(string.Empty, Encoding.UTF8.GetString(data));
                total += TextStats.Words(scene.Body);
            }
        }
        return total;
    }

    public async Task<string> UniqueNameAsync(string baseSlug, IReadOnlyList<string> refPrefixes)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prefix in refPrefixes)
        {
            var fullPrefix = prefix.StartsWith("refs/", StringComparison.Ordinal) ? prefix : "refs/" + prefix;
            foreach (var r in await engine.ReferencesUnderAsync(fullPrefix))
                existing.Add(r[fullPrefix.Length..]);
        }

        if (!existing.Contains(baseSlug)) return baseSlug;
        var n = 2;
        while (existing.Contains($"{baseSlug}-{n}")) n++;
        return $"{baseSlug}-{n}";
    }

    public async Task<List<Experiment>> ExperimentsAsync()
    {
        var main = await MainBranchAsync();
        var result = new List<Experiment>();

        foreach (var (prefix, isShelved) in new[] { (ExperimentPrefix, false), (ShelvedPrefix, true) })
        {
            foreach (var fullRef in await engine.ReferencesUnderAsync("refs/heads/" + prefix))
            {
                var branch = fullRef["refs/heads/".Length..];
                var tip = await engine.ResolveAsync(fullRef);
                if (tip is null) continue;
                var commits = await engine.LogAsync([tip], limit: 1);
                var lastChange = commits.FirstOrDefault()?.Date ?? DateTimeOffset.MinValue;
                var ab = await engine.AheadBehindAsync(branch, main) ?? (0, 0);
                var hasManifest = await engine.ShowAsync(Manifest.FileName, tip) is not null;
                var name = await DisplayNameAsync(branch);
                result.Add(new Experiment(branch, name, isShelved, tip, lastChange, ab.Ahead, ab.Behind, hasManifest));
            }
        }

        return result.OrderBy(e => e.IsShelved).ThenByDescending(e => e.LastChange).ToList();
    }

    public async Task<string> StartExperimentAsync(string name, bool carryChanges, Func<Task> save)
    {
        var trimmed = name.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new ExperimentException("Das Experiment braucht einen Namen.");

        if (!carryChanges)
            await save();

        var slug = await UniqueNameAsync(Slug.Make(trimmed), ["heads/" + ExperimentPrefix, "heads/" + ShelvedPrefix]);
        var branch = ExperimentPrefix + slug;
        var head = await engine.ResolveAsync("HEAD") ?? throw new ExperimentException("Noch keine Version vorhanden.");
        await engine.CreateBranchAsync(branch, head);
        await engine.SetBranchDescriptionAsync(branch, trimmed);
        await engine.SwitchBranchAsync(branch);
        return branch;
    }

    public async Task SwitchToAsync(string branch, Func<Task> save)
    {
        var tip = await engine.ResolveAsync("refs/heads/" + branch)
            ?? throw new ExperimentException($"Die Fassung „{branch}“ existiert nicht.");
        if (await engine.ShowAsync(Manifest.FileName, tip) is null)
            throw new ExperimentException($"„{branch}“ enthält kein Zadur-Buch (manuscript.yaml fehlt).");

        await save();
        await engine.SwitchBranchAsync(branch);
    }

    public async Task<string> ShelveAsync(string branch, Func<Task> save)
    {
        if (!branch.StartsWith(ExperimentPrefix, StringComparison.Ordinal))
            throw new ExperimentException("Nur Experimente können abgelegt werden.");

        var current = await engine.CurrentBranchAsync();
        if (current == branch)
        {
            var main = await MainBranchAsync();
            await SwitchToAsync(main, save);
        }

        var slug = branch[ExperimentPrefix.Length..];
        var unique = await UniqueNameAsync(slug, ["heads/" + ShelvedPrefix]);
        var newName = ShelvedPrefix + unique;
        var desc = await engine.BranchDescriptionAsync(branch);
        await engine.RenameBranchAsync(branch, newName);
        if (!string.IsNullOrWhiteSpace(desc))
            await engine.SetBranchDescriptionAsync(newName, desc);
        return newName;
    }

    public async Task<string> UnshelveAsync(string branch)
    {
        if (!branch.StartsWith(ShelvedPrefix, StringComparison.Ordinal))
            throw new ExperimentException("Nur abgelegte Experimente können zurückgeholt werden.");

        var slug = branch[ShelvedPrefix.Length..];
        var unique = await UniqueNameAsync(slug, ["heads/" + ExperimentPrefix]);
        var newName = ExperimentPrefix + unique;
        var desc = await engine.BranchDescriptionAsync(branch);
        await engine.RenameBranchAsync(branch, newName);
        if (!string.IsNullOrWhiteSpace(desc))
            await engine.SetBranchDescriptionAsync(newName, desc);
        return newName;
    }

    public async Task<ExperimentChanges> ChangesInAsync(string branch)
    {
        var main = await MainBranchAsync();
        var tip = await engine.ResolveAsync("refs/heads/" + branch) ?? branch;
        var mergeBase = await engine.MergeBaseAsync(main, tip);
        if (mergeBase is null)
            return new ExperimentChanges([], false, [], 0);

        var baseFiles = await engine.FilesAtAsync(mergeBase);
        var expFiles = await engine.FilesAtAsync(tip);
        var mainFiles = await engine.FilesAtAsync(main);

        var neededOids = new HashSet<string>(StringComparer.Ordinal);
        var sceneChangesRaw = new List<(string Id, SceneChangeKind Kind, string? BaseOid, string? ExpOid)>();
        var otherFiles = new List<string>();
        var structureChanged = baseFiles.GetValueOrDefault(Manifest.FileName) != expFiles.GetValueOrDefault(Manifest.FileName);

        var allPaths = baseFiles.Keys.Union(expFiles.Keys).OrderBy(p => p, StringComparer.Ordinal);
        foreach (var path in allPaths)
        {
            var bOid = baseFiles.GetValueOrDefault(path);
            var eOid = expFiles.GetValueOrDefault(path);
            if (bOid == eOid) continue;

            if (path == Manifest.FileName) continue;
            if (path.StartsWith(SceneFile.Folder + "/", StringComparison.Ordinal) && path.EndsWith(".md", StringComparison.Ordinal))
            {
                var id = path[(SceneFile.Folder.Length + 1)..^3];
                var kind = bOid is null ? SceneChangeKind.Added : eOid is null ? SceneChangeKind.Removed : SceneChangeKind.Edited;
                sceneChangesRaw.Add((id, kind, bOid, eOid));
                if (bOid is not null) neededOids.Add(bOid);
                if (eOid is not null) neededOids.Add(eOid);
            }
            else
            {
                otherFiles.Add(path);
            }
        }

        var blobs = await engine.BlobsAsync(neededOids.ToList());
        var scenes = new List<SceneChange>();
        foreach (var item in sceneChangesRaw)
        {
            var baseScene = item.BaseOid is not null && blobs.TryGetValue(item.BaseOid, out var bd)
                ? SceneFile.Parse(item.Id, Encoding.UTF8.GetString(bd)) : null;
            var expScene = item.ExpOid is not null && blobs.TryGetValue(item.ExpOid, out var ed)
                ? SceneFile.Parse(item.Id, Encoding.UTF8.GetString(ed)) : null;

            var title = expScene?.DisplayTitle ?? baseScene?.DisplayTitle ?? item.Id;
            var delta = (expScene is not null ? TextStats.Words(expScene.Body) : 0) -
                        (baseScene is not null ? TextStats.Words(baseScene.Body) : 0);
            scenes.Add(new SceneChange(item.Id, title, item.Kind, delta));
        }

        var mainChangedScenes = baseFiles.Keys.Union(mainFiles.Keys)
            .Count(p => p.StartsWith(SceneFile.Folder + "/", StringComparison.Ordinal) &&
                        p.EndsWith(".md", StringComparison.Ordinal) &&
                        baseFiles.GetValueOrDefault(p) != mainFiles.GetValueOrDefault(p));

        return new ExperimentChanges(scenes, structureChanged, otherFiles, mainChangedScenes);
    }

    public async Task<ScenesToAdopt> ScenesToAdoptAsync(IReadOnlyList<string> sceneIds, string branch)
    {
        var tip = await engine.ResolveAsync("refs/heads/" + branch) ?? branch;
        var manifestBytes = await engine.ShowAsync(Manifest.FileName, tip);
        Manifest? structure = null;
        if (manifestBytes is not null)
        {
            try { structure = Manifest.Parse(Encoding.UTF8.GetString(manifestBytes)); }
            catch { /* ignore */ }
        }

        var scenes = new List<(string Id, byte[] Data)>();
        var titles = new List<string>();
        foreach (var id in sceneIds)
        {
            var data = await engine.ShowAsync($"{SceneFile.Folder}/{id}.md", tip);
            if (data is null) continue;
            scenes.Add((id, data));
            titles.Add(SceneFile.Parse(id, Encoding.UTF8.GetString(data)).DisplayTitle);
        }

        var expName = await DisplayNameAsync(branch);
        var subject = $"Aus Experiment „{expName}“ übernommen: {VersionMessage.FormatList(titles)}";
        return new ScenesToAdopt(scenes, structure, subject, [$"Crea-Adopted-From: {branch} {tip}"]);
    }

    public async Task<List<Milestone>> MilestonesAsync()
    {
        var milestoneTags = await engine.TagsUnderAsync(MilestonePrefix);
        var exportTags = await engine.TagsUnderAsync(ExportTagPrefix);
        return milestoneTags.Concat(exportTags)
            .OrderByDescending(t => t.Date)
            .Select(t => new Milestone(t.Name, t.Subject, t.Body, t.Commit, t.Date))
            .ToList();
    }

    public async Task<Milestone> SetMilestoneAsync(string name, string? note, string fallbackName, Func<Task> save)
    {
        var trimmed = name.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new ExperimentException("Der Meilenstein braucht einen Namen.");

        await save();
        var slug = await UniqueNameAsync(Slug.Make(trimmed), ["tags/" + MilestonePrefix]);
        var tag = MilestonePrefix + slug;
        var msg = string.IsNullOrWhiteSpace(note) ? trimmed + "\n" : $"{trimmed}\n\n{note.Trim()}\n";
        await engine.CreateTagAsync(tag, "HEAD", msg, fallbackName);
        var head = await engine.ResolveAsync("HEAD") ?? string.Empty;
        return new Milestone(tag, trimmed, string.IsNullOrWhiteSpace(note) ? null : note.Trim(), head, DateTimeOffset.Now);
    }

    public async Task<BranchRelation> RelationAsync(string local, string remote)
    {
        var ab = await engine.AheadBehindAsync(local, remote);
        if (ab is null) return new BranchRelation(BranchRelationKind.Diverged);
        var (ahead, behind) = ab.Value;
        if (ahead == 0 && behind == 0) return new BranchRelation(BranchRelationKind.Same);
        if (ahead > 0 && behind == 0) return new BranchRelation(BranchRelationKind.Ahead, ahead);
        if (ahead == 0 && behind > 0) return new BranchRelation(BranchRelationKind.Behind, behind);
        return new BranchRelation(BranchRelationKind.Diverged);
    }

    public async Task<ExperimentSyncResult> IntegrateExperimentsAsync(string remote, string currentBranch, Func<Task> save)
    {
        var updated = new List<string>();
        var warnings = new List<string>();
        var movedCurrent = false;

        var remotePrefix = $"refs/remotes/{remote}/";
        var remoteRefs = await engine.ReferencesUnderAsync(remotePrefix);
        var remoteShelved = remoteRefs
            .Where(r => r.StartsWith(remotePrefix + ShelvedPrefix, StringComparison.Ordinal))
            .ToDictionary(r => r[(remotePrefix + ShelvedPrefix).Length..], r => r, StringComparer.Ordinal);

        // Auto-shelve local active experiments that were shelved on server at the exact same tip
        foreach (var (slug, rRef) in remoteShelved)
        {
            var localActive = ExperimentPrefix + slug;
            var localTip = await engine.ResolveAsync("refs/heads/" + localActive);
            var remoteTip = await engine.ResolveAsync(rRef);
            if (localTip is not null && remoteTip == localTip && currentBranch != localActive)
            {
                await engine.RenameBranchAsync(localActive, ShelvedPrefix + slug);
                updated.Add(await DisplayNameAsync(ShelvedPrefix + slug));
            }
        }

        foreach (var rRef in remoteRefs)
        {
            var branch = rRef[remotePrefix.Length..];
            if (!branch.StartsWith(ExperimentPrefix, StringComparison.Ordinal) &&
                !branch.StartsWith(ShelvedPrefix, StringComparison.Ordinal))
                continue;

            var remoteTip = await engine.ResolveAsync(rRef);
            if (remoteTip is null) continue;

            // Don't resurrect an experiment that is already shelved locally
            if (branch.StartsWith(ExperimentPrefix, StringComparison.Ordinal))
            {
                var slug = branch[ExperimentPrefix.Length..];
                var localShelvedTip = await engine.ResolveAsync("refs/heads/" + ShelvedPrefix + slug);
                if (localShelvedTip is not null && await engine.IsAncestorAsync(remoteTip, localShelvedTip))
                    continue;
            }

            var localRef = "refs/heads/" + branch;
            var localTip = await engine.ResolveAsync(localRef);
            if (localTip is null)
            {
                await engine.CreateBranchAsync(branch, remoteTip);
                updated.Add(await DisplayNameAsync(branch));
                continue;
            }

            var rel = await RelationAsync(localRef, rRef);
            if (rel.Kind == BranchRelationKind.Behind)
            {
                if (currentBranch == branch)
                {
                    await save();
                    rel = await RelationAsync(localRef, rRef);
                    if (rel.Kind == BranchRelationKind.Behind)
                    {
                        await engine.FastForwardAsync(remoteTip);
                        movedCurrent = true;
                        updated.Add(await DisplayNameAsync(branch));
                    }
                    else if (rel.Kind == BranchRelationKind.Diverged)
                    {
                        warnings.Add($"Experiment „{await DisplayNameAsync(branch)}“ hat auf zwei Geräten unterschiedliche Änderungen.");
                    }
                }
                else
                {
                    await engine.SetReferenceAsync(localRef, remoteTip);
                    updated.Add(await DisplayNameAsync(branch));
                }
            }
            else if (rel.Kind == BranchRelationKind.Diverged)
            {
                warnings.Add($"Experiment „{await DisplayNameAsync(branch)}“ hat auf zwei Geräten unterschiedliche Änderungen.");
            }
        }

        return new ExperimentSyncResult(updated, warnings, movedCurrent);
    }

    public async Task<List<string>> PushSpecsAsync(string remote, string device, IReadOnlyList<string> notes)
    {
        var specs = new List<string>();
        var localHeads = await engine.ReferencesUnderAsync("refs/heads/");
        var localSet = localHeads.ToHashSet(StringComparer.Ordinal);

        foreach (var localRef in localHeads)
        {
            var branch = localRef["refs/heads/".Length..];
            var tracking = $"refs/remotes/{remote}/{branch}";
            if (await engine.ResolveAsync(tracking) is null)
            {
                specs.Add($"{localRef}:{localRef}");
            }
            else
            {
                var rel = await RelationAsync(localRef, tracking);
                if (rel.Kind == BranchRelationKind.Ahead)
                    specs.Add($"{localRef}:{localRef}");
            }
        }

        // Propagate shelving deletions on remote
        foreach (var localRef in localHeads.Where(r => r.StartsWith("refs/heads/" + ShelvedPrefix, StringComparison.Ordinal)))
        {
            var slug = localRef[("refs/heads/" + ShelvedPrefix).Length..];
            if (localSet.Contains("refs/heads/" + ExperimentPrefix + slug)) continue;
            var remoteActive = $"refs/remotes/{remote}/{ExperimentPrefix}{slug}";
            var remoteActiveTip = await engine.ResolveAsync(remoteActive);
            var localShelvedTip = await engine.ResolveAsync(localRef);
            if (remoteActiveTip is not null && localShelvedTip is not null &&
                await engine.IsAncestorAsync(remoteActiveTip, localShelvedTip))
            {
                specs.Add($":refs/heads/{ExperimentPrefix}{slug}");
            }
        }

        // Notes refs
        foreach (var noteRef in notes)
        {
            var localTip = await engine.ResolveAsync(noteRef);
            if (localTip is null) continue;
            var sub = noteRef["refs/notes/".Length..];
            var remoteNote = $"refs/notes/{remote}/{sub}";
            if (localTip != await engine.ResolveAsync(remoteNote))
                specs.Add($"{noteRef}:{noteRef}");
        }

        // Force-push this device's own snapshot ref only
        var snapRef = Snapshots.Ref(device);
        if (await engine.ResolveAsync(snapRef) is not null)
            specs.Add($"+{snapRef}:{snapRef}");

        return specs;
    }

    public async Task MergeNotesAsync(string remote, string fallbackName)
    {
        foreach (var noteRef in SyncedNotes)
        {
            var sub = noteRef["refs/notes/".Length..];
            var remoteNote = $"refs/notes/{remote}/{sub}";
            var remoteTip = await engine.ResolveAsync(remoteNote);
            if (remoteTip is null) continue;

            if (await engine.ResolveAsync(noteRef) is null)
                await engine.SetReferenceAsync(noteRef, remoteTip);
            else
                await engine.MergeNotesAsync(remoteNote, noteRef, fallbackName);
        }
    }
}
