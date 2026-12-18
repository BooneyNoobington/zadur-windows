using System.Globalization;
using System.Text;
using YamlDotNet.RepresentationModel;

namespace Zadur.Core.Model;

public sealed record WordComment(string Author, string Text, string Anchor, bool Placed = false);

public sealed class FeedbackEntry
{
    public const string Folder = "feedback";
    public const string AttachmentsFolder = "feedback/attachments";

    private static readonly HashSet<string> KnownKeys = new(StringComparer.Ordinal)
    {
        "from", "received", "refersTo", "status", "attachments", "wordComments"
    };

    public string Id { get; set; }
    public string From { get; set; }
    public DateOnly Received { get; set; }
    public string? RefersTo { get; set; }
    public bool IsDone { get; set; }
    public string Text { get; set; }
    public List<string> Attachments { get; set; }
    public List<WordComment> WordComments { get; set; }
    public List<UnknownYamlKey> Unknown { get; set; }

    public FeedbackEntry(
        string id,
        string from,
        DateOnly received,
        string? refersTo = null,
        bool isDone = false,
        string text = "",
        List<string>? attachments = null,
        List<WordComment>? wordComments = null,
        List<UnknownYamlKey>? unknown = null)
    {
        Id = id;
        From = from;
        Received = received;
        RefersTo = refersTo;
        IsDone = isDone;
        Text = text;
        Attachments = attachments ?? [];
        WordComments = wordComments ?? [];
        Unknown = unknown ?? [];
    }

    public int OpenComments => WordComments.Count(c => !c.Placed);

    public static FeedbackEntry? Parse(string id, string raw)
    {
        var normalized = YamlHelpers.NormalizeLf(raw);
        var (_, yaml, body) = SceneFile.SplitFrontMatter(normalized);
        if (yaml is null)
            return null;

        var map = YamlHelpers.ParseMapping(yaml);
        if (map is null)
            return null;

        var from = map.GetString("from")?.Trim() ?? string.Empty;
        var receivedStr = map.GetString("received")?.Trim() ?? string.Empty;
        var received = DateOnly.TryParseExact(receivedStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : DateOnly.FromDateTime(DateTime.Now);

        var refersTo = map.GetString("refersTo")?.Trim();
        if (string.IsNullOrEmpty(refersTo)) refersTo = null;
        var isDone = string.Equals(map.GetString("status")?.Trim(), "done", StringComparison.OrdinalIgnoreCase);

        var attachments = new List<string>();
        if (map.TryGetNode("attachments", out var aNode) && aNode is YamlSequenceNode aSeq)
        {
            foreach (var s in aSeq.Children.OfType<YamlScalarNode>())
                if (!string.IsNullOrWhiteSpace(s.Value)) attachments.Add(s.Value.Trim());
        }

        var wordComments = new List<WordComment>();
        if (map.TryGetNode("wordComments", out var wcNode) && wcNode is YamlSequenceNode wcSeq)
        {
            foreach (var cm in wcSeq.Children.OfType<YamlMappingNode>())
            {
                var author = cm.GetString("author") ?? string.Empty;
                var anchor = cm.GetString("anchor") ?? string.Empty;
                var text = cm.GetString("text") ?? string.Empty;
                var placed = string.Equals(cm.GetString("placed"), "true", StringComparison.OrdinalIgnoreCase);
                wordComments.Add(new WordComment(author, text, anchor, placed));
            }
        }

        var unknown = new List<UnknownYamlKey>();
        foreach (var kv in map.Children)
        {
            if (kv.Key is YamlScalarNode k && k.Value is not null && !KnownKeys.Contains(k.Value))
                unknown.Add(new UnknownYamlKey(k.Value, YamlHelpers.CloneNode(kv.Value)));
        }

        return new FeedbackEntry(id, from, received, refersTo, isDone, body, attachments, wordComments, unknown);
    }

    public string Serialized()
    {
        var map = new YamlMappingNode();
        map.Add(YamlHelpers.Plain("from"), YamlHelpers.Quoted(From));
        map.Add(YamlHelpers.Plain("received"), YamlHelpers.Plain(Received.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(RefersTo))
            map.Add(YamlHelpers.Plain("refersTo"), YamlHelpers.Quoted(RefersTo.Trim()));
        map.Add(YamlHelpers.Plain("status"), YamlHelpers.Plain(IsDone ? "done" : "open"));

        if (Attachments.Count > 0)
        {
            var seq = new YamlSequenceNode();
            foreach (var a in Attachments) seq.Add(YamlHelpers.Quoted(a));
            map.Add(YamlHelpers.Plain("attachments"), seq);
        }

        if (WordComments.Count > 0)
        {
            var seq = new YamlSequenceNode();
            foreach (var c in WordComments)
            {
                var cm = new YamlMappingNode();
                cm.Add(YamlHelpers.Plain("author"), YamlHelpers.Quoted(c.Author));
                cm.Add(YamlHelpers.Plain("anchor"), YamlHelpers.Quoted(c.Anchor));
                cm.Add(YamlHelpers.Plain("text"), YamlHelpers.Quoted(c.Text));
                cm.Add(YamlHelpers.Plain("placed"), YamlHelpers.Quoted(c.Placed ? "true" : "false"));
                seq.Add(cm);
            }
            map.Add(YamlHelpers.Plain("wordComments"), seq);
        }

        foreach (var u in Unknown)
            map.Add(YamlHelpers.Plain(u.Key), YamlHelpers.CloneNode(u.Value));

        var yaml = YamlHelpers.EmitNode(map);
        return $"---\n{yaml}---\n{YamlHelpers.NormalizeLf(Text)}";
    }
}

public sealed class FeedbackFolder(string bookDir)
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public string FolderPath => Path.Combine(bookDir, FeedbackEntry.Folder);
    public string AttachmentsPath => Path.Combine(bookDir, FeedbackEntry.Folder, "attachments");

    public List<FeedbackEntry> Entries()
    {
        if (!Directory.Exists(FolderPath))
            return [];

        var list = new List<FeedbackEntry>();
        foreach (var file in Directory.EnumerateFiles(FolderPath, "*.md"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            var parsed = FeedbackEntry.Parse(id, File.ReadAllText(file, Encoding.UTF8));
            if (parsed is not null)
                list.Add(parsed);
        }

        list.Sort((a, b) =>
        {
            var dc = a.IsDone.CompareTo(b.IsDone);
            if (dc != 0) return dc;
            var rc = b.Received.CompareTo(a.Received);
            if (rc != 0) return rc;
            return string.CompareOrdinal(a.Id, b.Id);
        });
        return list;
    }

    public FeedbackEntry? Entry(string id)
    {
        var path = Path.Combine(FolderPath, id + ".md");
        if (!File.Exists(path)) return null;
        return FeedbackEntry.Parse(id, File.ReadAllText(path, Encoding.UTF8));
    }

    public void Save(FeedbackEntry entry)
    {
        Directory.CreateDirectory(FolderPath);
        var path = Path.Combine(FolderPath, entry.Id + ".md");
        File.WriteAllText(path, entry.Serialized(), Utf8NoBom);
    }

    public FeedbackEntry Add(
        string from,
        DateOnly received,
        string? refersTo,
        string text,
        IEnumerable<string>? attachmentSourcePaths = null,
        List<WordComment>? wordComments = null)
    {
        var slug = Slug.Make(string.IsNullOrWhiteSpace(from) ? "Rueckmeldung" : from);
        var id = $"{received:yyyy-MM-dd}-{slug}-{ZadurId.Make()}";
        var copiedFiles = new List<string>();
        var storedRefs = new List<string>();

        try
        {
            if (attachmentSourcePaths is not null)
            {
                foreach (var src in attachmentSourcePaths)
                {
                    if (!File.Exists(src)) continue;
                    Directory.CreateDirectory(AttachmentsPath);
                    var origName = Path.GetFileName(src);
                    var safeName = $"{id}-{origName}";
                    var dest = Path.Combine(AttachmentsPath, safeName);

                    var ext = Path.GetExtension(src).ToLowerInvariant();
                    if (ext is ".jpg" or ".jpeg")
                    {
                        var raw = File.ReadAllBytes(src);
                        var stripped = CoverFile.WithoutLocation(raw) ?? raw;
                        File.WriteAllBytes(dest, stripped);
                    }
                    else
                    {
                        File.Copy(src, dest, overwrite: true);
                    }

                    copiedFiles.Add(dest);
                    storedRefs.Add($"{FeedbackEntry.AttachmentsFolder}/{safeName}");
                }
            }

            var entry = new FeedbackEntry(id, from.Trim(), received, refersTo, false, text, storedRefs, wordComments);
            Save(entry);
            return entry;
        }
        catch
        {
            foreach (var f in copiedFiles)
            {
                try { File.Delete(f); } catch { /* ignore */ }
            }
            throw;
        }
    }

    public string? AttachmentPath(string stored)
    {
        var name = stored.StartsWith(FeedbackEntry.AttachmentsFolder + "/", StringComparison.Ordinal)
            ? stored[(FeedbackEntry.AttachmentsFolder.Length + 1)..]
            : stored;

        if (string.IsNullOrEmpty(name) || name is "." or ".." ||
            name.Contains('/') || name.Contains('\\') || name.Contains('\0'))
            return null;

        return Path.Combine(AttachmentsPath, name);
    }

    public static string DisplayNameOfAttachment(string stored, FeedbackEntry entry)
    {
        var name = Path.GetFileName(stored);
        var prefix = entry.Id + "-";
        return name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name;
    }

    public void Delete(FeedbackEntry entry)
    {
        foreach (var att in entry.Attachments)
        {
            var path = AttachmentPath(att);
            if (path is not null && File.Exists(path))
                File.Delete(path);
        }
        var md = Path.Combine(FolderPath, entry.Id + ".md");
        if (File.Exists(md))
            File.Delete(md);
    }

    public FeedbackEntry? MarkPlaced(IEnumerable<int> indices, FeedbackEntry entry)
    {
        var fresh = Entry(entry.Id);
        if (fresh is null) return null;

        foreach (var idx in indices)
        {
            if (idx < 0 || idx >= entry.WordComments.Count) continue;
            var target = entry.WordComments[idx];
            var matchIdx = idx < fresh.WordComments.Count && SameComment(fresh.WordComments[idx], target)
                ? idx
                : fresh.WordComments.FindIndex(c => !c.Placed && SameComment(c, target));
            if (matchIdx >= 0)
                fresh.WordComments[matchIdx] = fresh.WordComments[matchIdx] with { Placed = true };
        }

        Save(fresh);
        return fresh;
    }

    public Dictionary<int, SurroundingContext> SurroundingsOf(FeedbackEntry entry)
    {
        var result = new Dictionary<int, SurroundingContext>();
        if (entry.WordComments.Count == 0)
            return result;

        var extracted = new List<WordDocument.Found>();
        foreach (var att in entry.Attachments)
        {
            if (!att.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) continue;
            var path = AttachmentPath(att);
            if (path is null || !File.Exists(path)) continue;
            try
            {
                extracted.AddRange(WordDocument.Comments(path));
            }
            catch
            {
                // Best-effort context extraction
            }
        }

        var used = new bool[extracted.Count];
        for (var i = 0; i < entry.WordComments.Count; i++)
        {
            var wc = entry.WordComments[i];
            for (var j = 0; j < extracted.Count; j++)
            {
                if (used[j]) continue;
                var f = extracted[j];
                if (SameComment(f.Comment, wc))
                {
                    used[j] = true;
                    result[i] = new SurroundingContext(f.Before, f.After);
                    break;
                }
            }
        }
        return result;
    }

    private static bool SameComment(WordComment a, WordComment b) =>
        a.Author == b.Author && a.Text == b.Text && a.Anchor == b.Anchor;
}
