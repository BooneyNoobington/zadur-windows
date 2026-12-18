using System.Globalization;
using System.Text;

namespace Zadur.Core.Model;

public sealed class VersionMessage
{
    public const string FeedbackFolder = "feedback";
    public const string SignersFolder = "signers";

    public string Subject { get; }
    public List<string> Trailers { get; }
    public int WordsDelta { get; }
    public string Text => $"{Subject}\n\n{string.Join("\n", Trailers)}\n";

    public VersionMessage(
        IEnumerable<string> changedPaths,
        Manifest manifest,
        IReadOnlyDictionary<string, byte[]?> before,
        Func<string, SceneFile?> readCurrentScene,
        int totalWords,
        int? activeMinutes = null,
        string? customSubject = null,
        IEnumerable<string>? extraTrailers = null)
    {
        var unique = changedPaths.Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToList();

        var edited = new List<string>();
        var added = new List<string>();
        var removed = new List<string>();
        var touchedSceneIds = new List<string>();
        var structureChanged = false;
        var wordsChanged = false;
        var feedbackChanged = false;
        var wikiChanged = false;
        var signersChanged = false;
        var delta = 0;

        foreach (var path in unique)
        {
            if (path == Manifest.FileName)
            {
                Manifest? last = null;
                if (before.TryGetValue(path, out var prevBytes) && prevBytes is not null)
                {
                    try { last = Manifest.Parse(Encoding.UTF8.GetString(prevBytes)); }
                    catch { /* ignore */ }
                }

                var comparable = manifest.DeepClone();
                comparable.Words = last?.Words is null ? null : [.. last.Words];
                if (last is not null && comparable.Equals(last))
                    wordsChanged = true;
                else
                    structureChanged = true;
            }
            else if (path.StartsWith(FeedbackFolder + "/", StringComparison.Ordinal))
            {
                feedbackChanged = true;
            }
            else if (path.StartsWith(WikiEntry.Folder + "/", StringComparison.Ordinal))
            {
                wikiChanged = true;
            }
            else if (path.StartsWith(SignersFolder + "/", StringComparison.Ordinal))
            {
                signersChanged = true;
            }
            else if (path.StartsWith(SceneFile.Folder + "/", StringComparison.Ordinal) &&
                     path.EndsWith(".md", StringComparison.Ordinal))
            {
                var id = path[(SceneFile.Folder.Length + 1)..^3];
                touchedSceneIds.Add(id);

                before.TryGetValue(path, out var prevBytes);
                var prevScene = prevBytes is not null ? SceneFile.Parse(id, Encoding.UTF8.GetString(prevBytes)) : null;
                var nowScene = readCurrentScene(id);

                var prevWords = prevScene is not null ? TextStats.Words(prevScene.Body) : 0;
                var nowWords = nowScene is not null ? TextStats.Words(nowScene.Body) : 0;
                delta += nowWords - prevWords;

                if (prevScene is null && nowScene is not null)
                    added.Add(nowScene.DisplayTitle);
                else if (prevScene is not null && nowScene is null)
                    removed.Add(prevScene.DisplayTitle);
                else if (nowScene is not null)
                    edited.Add(nowScene.DisplayTitle);
            }
        }

        WordsDelta = delta;

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(customSubject))
        {
            parts.Add(customSubject.Trim());
        }
        else
        {
            if (edited.Count > 0) parts.Add("Bearbeitet: " + FormatList(edited));
            if (added.Count > 0) parts.Add("Neu: " + FormatList(added));
            if (removed.Count > 0) parts.Add("Entfernt: " + FormatList(removed));
            if (structureChanged) parts.Add("Struktur geändert");
            if (feedbackChanged) parts.Add("Feedback");
            if (wikiChanged) parts.Add("Wiki");
            if (signersChanged) parts.Add("Signatur-Schlüssel");
            if (wordsChanged) parts.Add("Wörterbuch");
            if (parts.Count == 0) parts.Add("Sonstige Änderungen");
        }

        if (delta != 0)
            parts.Add($"{Signed(delta)} Wörter");

        Subject = string.Join(" · ", parts);

        var trailers = new List<string>
        {
            $"Crea-Words: {totalWords.ToString(CultureInfo.InvariantCulture)}",
            $"Crea-Words-Delta: {Signed(delta)}"
        };
        if (activeMinutes is > 0)
            trailers.Add($"Crea-Active-Minutes: {activeMinutes.Value.ToString(CultureInfo.InvariantCulture)}");
        if (touchedSceneIds.Count > 0)
        {
            touchedSceneIds.Sort(StringComparer.Ordinal);
            trailers.Add($"Crea-Scenes: {string.Join(",", touchedSceneIds)}");
        }
        if (extraTrailers is not null)
            trailers.AddRange(extraTrailers);

        Trailers = trailers;
    }

    public static List<string> ComparedPaths(IEnumerable<string> changedPaths) =>
        changedPaths
            .Where(p => p == Manifest.FileName ||
                        (p.StartsWith(SceneFile.Folder + "/", StringComparison.Ordinal) &&
                         p.EndsWith(".md", StringComparison.Ordinal)))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public static string FormatList(IReadOnlyList<string> titles)
    {
        if (titles.Count == 0) return string.Empty;
        if (titles.Count <= 3)
            return string.Join(", ", titles.Select(t => $"„{t}“"));
        return $"„{titles[0]}“, „{titles[1]}“ und {titles.Count - 2} weitere";
    }

    public static string Signed(int n) => n > 0 ? $"+{n}" : n.ToString(CultureInfo.InvariantCulture);

    public static string Adopted(string experimentName, string branch, string tip, int words) =>
        $"Experiment „{experimentName}“ übernommen\n\nCrea-Words: {words}\nCrea-Adopted-From: {branch} {tip}\n";

    public static string Merged(string upstream, string tip, int words) =>
        $"Mit dem Server zusammengeführt\n\nCrea-Words: {words}\nCrea-Merged-From: {upstream} {tip}\n";
}
