using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zadur.Core.Model;

public static class TextSearch
{
    private static readonly CompareInfo InvariantCompare = CultureInfo.InvariantCulture.CompareInfo;

    /// <summary>
    /// Plain substring search returning non-overlapping UTF-16 ranges.
    /// Accent-sensitive always, optionally case-insensitive, treating NFC and NFD forms as equivalent.
    /// </summary>
    public static List<TextRange> Ranges(string query, string text, bool caseSensitive = false)
    {
        var result = new List<TextRange>();
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(text))
            return result;

        var options = caseSensitive ? CompareOptions.None : CompareOptions.IgnoreCase;
        var pos = 0;
        while (pos < text.Length)
        {
            var rel = InvariantCompare.IndexOf(text.AsSpan(pos), query.AsSpan(), options, out var matchLength);
            if (rel < 0 || matchLength <= 0)
                break;
            var found = pos + rel;
            result.Add(new TextRange(found, matchLength));
            pos = found + matchLength;
        }
        return result;
    }

    public static (string Text, int Count) ReplacingAll(string query, string replacement, string text)
    {
        var matches = Ranges(query, text, caseSensitive: true);
        if (matches.Count == 0)
            return (text, 0);

        var sb = new StringBuilder(text);
        for (var i = matches.Count - 1; i >= 0; i--)
        {
            var r = matches[i];
            sb.Remove(r.Start, r.Length);
            sb.Insert(r.Start, replacement);
        }
        return (sb.ToString(), matches.Count);
    }
}

public sealed record BookSearchMatch(string SceneId, TextRange Range);

public sealed class BookSearch
{
    private readonly List<string> _order = [];

    public string Query { get; }
    public List<BookSearchMatch> Matches { get; } = [];

    public BookSearch()
    {
        Query = string.Empty;
    }

    public BookSearch(string query, bool caseSensitive, IEnumerable<(string SceneId, string Text)> scenes)
    {
        Query = query;
        foreach (var (sceneId, text) in scenes)
        {
            _order.Add(sceneId);
            foreach (var r in TextSearch.Ranges(query, text, caseSensitive))
                Matches.Add(new BookSearchMatch(sceneId, r));
        }
    }

    public int SceneCount => Matches.Select(m => m.SceneId).Distinct(StringComparer.Ordinal).Count();

    public List<int> IndicesIn(string sceneId)
    {
        var result = new List<int>();
        for (var i = 0; i < Matches.Count; i++)
        {
            if (Matches[i].SceneId == sceneId)
                result.Add(i);
        }
        return result;
    }

    public int? IndexIn(string sceneId, int from)
    {
        var firstInScene = -1;
        for (var i = 0; i < Matches.Count; i++)
        {
            if (Matches[i].SceneId != sceneId) continue;
            if (firstInScene < 0) firstInScene = i;
            if (Matches[i].Range.Start >= from) return i;
        }
        return firstInScene >= 0 ? firstInScene : null;
    }

    public int? IndexAfter(int? current, string currentSceneId, bool forward)
    {
        if (Matches.Count == 0)
            return null;

        if (current is not null && current.Value >= 0 && current.Value < Matches.Count)
            return (current.Value + (forward ? 1 : -1) + Matches.Count) % Matches.Count;

        var sceneOrder = _order.IndexOf(currentSceneId);
        if (forward)
        {
            for (var i = 0; i < Matches.Count; i++)
            {
                if (_order.IndexOf(Matches[i].SceneId) >= sceneOrder)
                    return i;
            }
            return 0;
        }

        for (var i = Matches.Count - 1; i >= 0; i--)
        {
            if (_order.IndexOf(Matches[i].SceneId) <= sceneOrder)
                return i;
        }
        return Matches.Count - 1;
    }

    public string Status(int? current)
    {
        if (string.IsNullOrEmpty(Query)) return string.Empty;
        if (Matches.Count == 0) return "Keine Treffer";
        return current is not null ? $"{current.Value + 1} von {Matches.Count}" : $"{Matches.Count} Treffer";
    }

    public string ReplaceAllQuestion(string replacement) =>
        string.IsNullOrEmpty(replacement)
            ? $"{Matches.Count} Treffer in {SceneCount} {(SceneCount == 1 ? "Szene" : "Szenen")} löschen?"
            : $"{Matches.Count} Treffer in {SceneCount} {(SceneCount == 1 ? "Szene" : "Szenen")} durch „{replacement}“ ersetzen?";

    public static string ReplaceAllExplanation =>
        "Vorher legt Zadur einen Schnappschuss an. In der offenen Szene macht Strg+Z die Änderung rückgängig; andere Szenen bleiben im Verlauf erhalten.";

    public static string Replaced(int count, int scenes) =>
        $"{count} Treffer in {scenes} {(scenes == 1 ? "Szene" : "Szenen")} ersetzt.";
}

public sealed partial record TextExcerpt(string Before, string After)
{
    private const int Farthest = 2000;

    [GeneratedRegex(@"\{>>[^\n]*?<<\}|\{==|==\}|\{>>|<<\}")]
    private static partial Regex CriticStripRegex();

    public static TextExcerpt Create(TextRange range, string text, int reach = 40)
    {
        if (string.IsNullOrEmpty(text))
            return new(string.Empty, string.Empty);

        var start = Math.Clamp(range.Start, 0, text.Length);
        var end = Math.Clamp(range.End, start, text.Length);

        var lineStart = text.LastIndexOf('\n', Math.Max(0, start - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        var lineEnd = text.IndexOf('\n', end);
        if (lineEnd < 0) lineEnd = text.Length;

        var headStart = Math.Max(lineStart, start - Farthest);
        var tailEnd = Math.Min(lineEnd, end + Farthest);

        var head = CriticStripRegex().Replace(text[headStart..start], string.Empty);
        var tail = CriticStripRegex().Replace(text[end..tailEnd], string.Empty).TrimEnd('\r', '\n');

        var before = TruncateStart(head, reach);
        var after = TruncateEnd(tail, reach);
        return new TextExcerpt(before, after);
    }

    private static string TruncateStart(string s, int reach)
    {
        if (s.Length <= reach) return s;
        var elements = StringInfo.ParseCombiningCharacters(s);
        var target = s.Length - reach;
        var cut = elements.FirstOrDefault(idx => idx >= target, target);
        return "…" + s[cut..];
    }

    private static string TruncateEnd(string s, int reach)
    {
        if (s.Length <= reach) return s;
        var elements = StringInfo.ParseCombiningCharacters(s);
        var cut = elements.LastOrDefault(idx => idx <= reach, reach);
        return s[..cut] + "…";
    }
}
