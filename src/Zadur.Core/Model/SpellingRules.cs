using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zadur.Core.Model;

public readonly record struct TextRange(int Start, int Length)
{
    public int End => Start + Length;
    public bool Intersects(TextRange other) => Start < other.End && other.Start < End;
}

public sealed record SpellingHint(TextRange Range, string Word, string Suggestion, string Reason);

public static partial class SpellingRules
{
    [GeneratedRegex(@"\{>>.*?<<\}", RegexOptions.Singleline)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex AlnumPartsRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(\p{L}[\p{L}\p{N}]*)(['’])s(?![\p{L}\p{N}])")]
    private static partial Regex ApostropheGenitiveRegex();

    private const string SibilantEndings = "sßxzSXZ";

    public static string Dictionary(string language, IReadOnlyList<string> available)
    {
        var normalized = language.Trim().Replace('_', '-');
        if (available.Count == 0)
            return normalized;

        var exact = available.FirstOrDefault(a => string.Equals(a.Replace('_', '-'), normalized, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        var baseLang = normalized.Split('-')[0];
        var exactBase = available.FirstOrDefault(a => string.Equals(a.Replace('_', '-'), baseLang, StringComparison.OrdinalIgnoreCase));
        if (exactBase is not null) return exactBase;

        var prefixed = available.FirstOrDefault(a => a.Replace('_', '-').StartsWith(baseLang + "-", StringComparison.OrdinalIgnoreCase));
        return prefixed ?? baseLang;
    }

    public static HashSet<string> NameParts(IEnumerable<string> names)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in names)
        {
            foreach (Match m in AlnumPartsRegex().Matches(entry))
                result.Add(m.Value);
        }
        return result;
    }

    public static HashSet<string> AllowedForms(IEnumerable<string> words)
    {
        var forms = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in words)
        {
            var trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            forms.Add(trimmed);

            foreach (Match m in AlnumPartsRegex().Matches(trimmed))
            {
                var part = m.Value;
                forms.Add(part);
                forms.Add(part + "s");
                if (part.Length > 0 && SibilantEndings.Contains(part[^1]))
                    forms.Add(part + "ens");
            }
        }
        return forms;
    }

    public static List<TextRange> CommentRanges(string text)
    {
        var ranges = new List<TextRange>();
        if (string.IsNullOrEmpty(text))
            return ranges;

        foreach (Match m in CommentRegex().Matches(text))
            ranges.Add(new TextRange(m.Index, m.Length));
        return ranges;
    }

    public static List<(TextRange Range, string Word)> FilterMisspellings(
        string text,
        IEnumerable<TextRange> rawMisspellings,
        ISet<string>? allowed = null)
    {
        var comments = CommentRanges(text);
        var result = new List<(TextRange, string)>();

        foreach (var r in rawMisspellings)
        {
            if (r.Start < 0 || r.Length <= 0 || r.End > text.Length)
                continue;
            if (comments.Any(c => c.Intersects(r)))
                continue;

            var word = text.Substring(r.Start, r.Length);
            if (allowed is not null && allowed.Contains(word))
                continue;

            result.Add((r, word));
        }

        return result;
    }

    public static List<SpellingHint> ApostropheHints(
        string text,
        string language,
        ISet<string> names,
        ISet<string> allowed)
    {
        var hints = new List<SpellingHint>();
        if (!language.StartsWith("de", StringComparison.Ordinal) || string.IsNullOrEmpty(text) || names.Count == 0)
            return hints;

        var comments = CommentRanges(text);
        foreach (Match m in ApostropheGenitiveRegex().Matches(text))
        {
            var range = new TextRange(m.Index, m.Length);
            if (comments.Any(c => c.Intersects(range)))
                continue;

            var word = m.Value;
            if (allowed.Contains(word))
                continue;

            var baseName = m.Groups[1].Value;
            var apostrophe = m.Groups[2].Value;
            if (!names.Contains(baseName))
                continue;

            // "Andrea's" is acceptable if "Andreas" is also a known name in this book
            if (names.Contains(baseName + "s"))
                continue;

            if (SibilantEndings.Contains(baseName[^1]))
            {
                hints.Add(new SpellingHint(
                    range,
                    word,
                    baseName + apostrophe,
                    "Bei Namen auf s, ß, x oder z steht im Genitiv nur der Apostroph."));
            }
            else
            {
                hints.Add(new SpellingHint(
                    range,
                    word,
                    baseName + "s",
                    "Im Deutschen steht beim Genitiv kein Apostroph."));
            }
        }

        return hints;
    }
}

public sealed record SpellingOccurrence(string SceneId, TextRange Range, TextExcerpt Excerpt)
{
    public string Id => $"{SceneId}-{Range.Start}";
}

public sealed record SpellingIssue(
    string Word,
    List<SpellingOccurrence> Occurrences,
    string? Suggestion,
    string? Reason)
{
    public string Id => Word;
    public HashSet<string> SceneIds => Occurrences.Select(o => o.SceneId).ToHashSet(StringComparer.Ordinal);
    public string Frequency => Occurrences.Count == 1 ? "1 Fundstelle" : $"{Occurrences.Count} Fundstellen";

    public static string Replaced(string word, string replacement, int count) =>
        count == 1
            ? $"„{word}“ einmal durch „{replacement}“ ersetzt."
            : $"„{word}“ {count}-mal durch „{replacement}“ ersetzt.";
}

public sealed class SpellingReview
{
    public sealed record Finds(
        List<(TextRange Range, string Word)> Misspellings,
        List<SpellingHint> Hints)
    {
        public List<TextRange> RangesOf(string word) =>
            Misspellings.Where(m => m.Word == word).Select(m => m.Range)
                .Concat(Hints.Where(h => h.Word == word).Select(h => h.Range))
                .OrderBy(r => r.Start)
                .ToList();
    }

    private readonly List<string> _order = [];
    private readonly Dictionary<string, (string Text, Finds Finds)> _byScene = new(StringComparer.Ordinal);

    public List<SpellingIssue> Issues { get; private set; } = [];

    public SpellingReview() { }

    public SpellingReview(IEnumerable<(string SceneId, string Text, Finds Finds)> scenes)
    {
        foreach (var s in scenes)
        {
            _order.Add(s.SceneId);
            _byScene[s.SceneId] = (s.Text, s.Finds);
        }
        Rebuild();
    }

    public void Update(string sceneId, string text, Finds finds)
    {
        if (!_order.Contains(sceneId))
            _order.Add(sceneId);
        _byScene[sceneId] = (text, finds);
        Rebuild();
    }

    public void Drop(string word, Func<string, bool> isStillUnknown)
    {
        Issues = Issues
            .Where(i => i.Word != word && (i.Reason is not null || isStillUnknown(i.Word)))
            .ToList();
    }

    public static string Replacing(IEnumerable<TextRange> ranges, string text, string replacement)
    {
        var sb = new StringBuilder(text);
        foreach (var r in ranges.OrderByDescending(r => r.Start))
        {
            if (r.Start >= 0 && r.End <= sb.Length)
            {
                sb.Remove(r.Start, r.Length);
                sb.Insert(r.Start, replacement);
            }
        }
        return sb.ToString();
    }

    private void Rebuild()
    {
        var map = new Dictionary<string, (List<SpellingOccurrence> Occurrences, string? Suggestion, string? Reason)>(StringComparer.Ordinal);

        foreach (var sceneId in _order)
        {
            if (!_byScene.TryGetValue(sceneId, out var entry)) continue;
            var combined = entry.Finds.Misspellings
                .Select(m => (m.Range, m.Word, Suggestion: (string?)null, Reason: (string?)null))
                .Concat(entry.Finds.Hints.Select(h => (h.Range, h.Word, Suggestion: (string?)h.Suggestion, Reason: (string?)h.Reason)))
                .OrderBy(x => x.Range.Start);

            foreach (var item in combined)
            {
                if (!map.TryGetValue(item.Word, out var bucket))
                {
                    bucket = ([], item.Suggestion, item.Reason);
                    map[item.Word] = bucket;
                }
                bucket.Occurrences.Add(new SpellingOccurrence(sceneId, item.Range, TextExcerpt.Create(item.Range, entry.Text)));
            }
        }

        var de = CultureInfo.GetCultureInfo("de-DE").CompareInfo;
        Issues = map
            .Select(kv => new SpellingIssue(kv.Key, kv.Value.Occurrences, kv.Value.Suggestion, kv.Value.Reason))
            .OrderByDescending(i => i.Occurrences.Count)
            .ThenBy(i => i.Word, Comparer<string>.Create((a, b) => de.Compare(a, b, CompareOptions.IgnoreCase)))
            .ToList();
    }
}
