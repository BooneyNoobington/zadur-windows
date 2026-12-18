using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zadur.Core.Model;

public enum NoteKind
{
    Comment,
    Todo
}

public sealed record NoteItem(
    string SceneId,
    string SceneTitle,
    NoteKind Kind,
    string? Author,
    string Text,
    string? Highlighted,
    int From,
    int To)
{
    public string Id => $"{SceneId}@{From}";
}

public static partial class CriticMarkup
{
    [GeneratedRegex(@"\{==([^\n]*?)==\}\{>>([^\n]*?)<<\}|\{>>([^\n]*?)<<\}")]
    private static partial Regex PatternRegex();

    [GeneratedRegex(@"^\s*TODO\b[:\s]*", RegexOptions.IgnoreCase)]
    private static partial Regex TodoPrefixRegex();

    [GeneratedRegex(@"^\s*@([^:\n]{1,40}):\s*")]
    private static partial Regex AuthorPrefixRegex();

    [GeneratedRegex(@"[\p{L}]+")]
    private static partial Regex LetterWordsRegex();

    public static List<NoteItem> Notes(string text, string sceneId, string sceneTitle)
    {
        var items = new List<NoteItem>();
        if (string.IsNullOrEmpty(text))
            return items;

        foreach (Match match in PatternRegex().Matches(text))
        {
            var from = match.Index;
            var to = match.Index + match.Length;
            string? highlighted = null;
            string rawComment;
            if (match.Groups[1].Success)
            {
                highlighted = match.Groups[1].Value;
                rawComment = match.Groups[2].Value;
            }
            else
            {
                rawComment = match.Groups[3].Value;
            }

            var todoMatch = TodoPrefixRegex().Match(rawComment);
            if (todoMatch.Success)
            {
                items.Add(new NoteItem(
                    sceneId, sceneTitle, NoteKind.Todo, null,
                    rawComment[todoMatch.Length..].Trim(),
                    highlighted, from, to));
                continue;
            }

            var authorMatch = AuthorPrefixRegex().Match(rawComment);
            if (authorMatch.Success)
            {
                items.Add(new NoteItem(
                    sceneId, sceneTitle, NoteKind.Comment,
                    authorMatch.Groups[1].Value.Trim(),
                    rawComment[authorMatch.Length..].Trim(),
                    highlighted, from, to));
                continue;
            }

            items.Add(new NoteItem(
                sceneId, sceneTitle, NoteKind.Comment, null,
                rawComment.Trim(), highlighted, from, to));
        }

        return items;
    }

    public static string? Removing(NoteItem note, string text)
    {
        if (note.From < 0 || note.To > text.Length || note.From >= note.To)
            return null;
        var slice = text[note.From..note.To];
        if (!slice.StartsWith('{') || !slice.EndsWith('}'))
            return null;

        var replacement = note.Highlighted ?? string.Empty;
        return string.Concat(text.AsSpan(0, note.From), replacement, text.AsSpan(note.To));
    }

    public static string? CommentAuthor(string? writer, IReadOnlyList<string> bookAuthors)
    {
        var trimmed = writer?.Trim();
        if (string.IsNullOrEmpty(trimmed) || bookAuthors.Count == 0)
            return null;
        if (bookAuthors.Any(a => SameName(trimmed, a)))
            return null;
        return trimmed;
    }

    public static bool SameName(string a, string b)
    {
        static HashSet<string> Words(string s)
        {
            var folded = RemoveDiacritics(s).ToLowerInvariant();
            return LetterWordsRegex().Matches(folded).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        }

        var wa = Words(a);
        var wb = Words(b);
        if (wa.Count == 0 || wb.Count == 0)
            return false;
        return wa.IsSubsetOf(wb) || wb.IsSubsetOf(wa);
    }

    public static string AuthorsLine(IReadOnlyList<string> authors) =>
        string.Join(", ", authors.Where(a => !string.IsNullOrWhiteSpace(a)));

    public static string FormatComment(string text, string? author = null, string? around = null)
    {
        var cleanText = text.Replace("\r\n", " ").Replace("\n", " ").Replace("<<}", "<< }", StringComparison.Ordinal).Trim();
        var prefix = string.Empty;
        if (!string.IsNullOrWhiteSpace(author))
        {
            var cleanAuthor = Regex.Replace(author.Replace(':', ' ').Replace("\r", " ").Replace("\n", " "), @"\s+", " ").Trim();
            if (cleanAuthor.Length > 40)
                cleanAuthor = cleanAuthor[..40].Trim();
            if (!string.IsNullOrEmpty(cleanAuthor))
                prefix = $"@{cleanAuthor}: ";
        }

        var commentPart = $"{{>>{prefix}{cleanText}<<}}";
        if (around is not null)
            return $"{{=={around}==}}{commentPart}";
        return commentPart;
    }

    public static (int From, int To, string Replacement) Placing(string commentText, string? author, int from, int to, string text)
    {
        var clampedFrom = Math.Clamp(from, 0, text.Length);
        var clampedTo = Math.Clamp(to, clampedFrom, text.Length);

        // Trim to first non-blank line
        var (lineFrom, lineTo) = FirstLine(text, clampedFrom, clampedTo);
        var existingConstructs = PatternRegex().Matches(text)
            .Select(m => (Start: m.Index, End: m.Index + m.Length))
            .ToList();

        var overlaps = existingConstructs.Any(c => lineFrom < c.End && lineTo > c.Start);
        if (!overlaps && lineFrom < lineTo)
        {
            var expanded = ExpandEmphasis(text, lineFrom, lineTo);
            if (expanded is not null && expanded.Value.From < expanded.Value.To)
            {
                var passage = text[expanded.Value.From..expanded.Value.To];
                return (expanded.Value.From, expanded.Value.To, FormatComment(commentText, author, passage));
            }
        }

        // Fall back to point comment right after any overlapping CriticMarkup
        var place = clampedTo;
        while (true)
        {
            var hit = existingConstructs.FirstOrDefault(c => place > c.Start && place < c.End);
            if (hit == default) break;
            place = hit.End;
        }
        return (place, place, FormatComment(commentText, author));
    }

    private static (int From, int To) FirstLine(string text, int from, int to)
    {
        var s = from;
        while (s < to && char.IsWhiteSpace(text[s])) s++;
        var e = s;
        while (e < to && text[e] != '\n' && text[e] != '\r') e++;
        while (e > s && char.IsWhiteSpace(text[e - 1])) e--;
        return (s, e);
    }

    private static (int From, int To)? ExpandEmphasis(string text, int from, int to)
    {
        var f = from;
        var t = to;
        foreach (var marker in new[] { '*', '_' })
        {
            // Expand outward if matching markers sit right on both sides
            while (f > 0 && t < text.Length && text[f - 1] == marker && text[t] == marker)
            {
                f--;
                t++;
            }

            // Count marker runs inside [f, t); if any run length occurs an odd number of times, avoid tearing emphasis
            var runs = new Dictionary<int, int>();
            var i = f;
            while (i < t)
            {
                if (text[i] == marker)
                {
                    var len = 0;
                    while (i + len < t && text[i + len] == marker) len++;
                    runs[len] = runs.GetValueOrDefault(len) + 1;
                    i += len;
                }
                else
                {
                    i++;
                }
            }

            if (runs.Values.Any(count => count % 2 != 0))
                return null;
        }
        return (f, t);
    }

    private static string RemoveDiacritics(string s)
    {
        var norm = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(norm.Length);
        foreach (var ch in norm)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    public static class OwnBookMark
    {
        private const string FileName = "zadur-own-book";

        private static string MarkerPath(string bookDir) =>
            Path.Combine(bookDir, SceneFile.DeviceFolder, FileName);

        public static bool IsSet(string bookDir) => File.Exists(MarkerPath(bookDir));

        public static void Set(bool ownBook, string bookDir)
        {
            var path = MarkerPath(bookDir);
            if (ownBook)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "1\n", new UTF8Encoding(false));
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
