using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zadur.Core.Model;

public sealed record SurroundingContext(string Before, string After);

public sealed class PassageFinder
{
    private const int Telling = 24;
    private const int EnoughAround = 8;

    private readonly List<string> _order = [];
    private readonly Dictionary<string, Plain> _plains = new(StringComparer.Ordinal);

    public PassageFinder(IEnumerable<(string SceneId, string Text)> texts)
    {
        foreach (var (id, text) in texts)
        {
            _order.Add(id);
            _plains[id] = new Plain(text, skipMarkup: true);
        }
    }

    public void Update(string sceneId, string text)
    {
        if (!_order.Contains(sceneId))
            _order.Add(sceneId);
        _plains[sceneId] = new Plain(text, skipMarkup: true);
    }

    public static TextRange? FindIn(string passage, string text, SurroundingContext? surroundings = null)
    {
        var finder = new PassageFinder([("_", text)]);
        var hit = finder.Find(passage, surroundings);
        return hit?.Range;
    }

    public (string SceneId, TextRange Range)? Find(string passage, SurroundingContext? surroundings = null)
    {
        var wanted = new Plain(passage, skipMarkup: false).Text;
        var beforeNoSpace = surroundings is null ? string.Empty : StripSpaces(new Plain(surroundings.Before, skipMarkup: false).Text);
        var afterNoSpace = surroundings is null ? string.Empty : StripSpaces(new Plain(surroundings.After, skipMarkup: false).Text);

        var knowsAround = (beforeNoSpace.Length + afterNoSpace.Length) >= EnoughAround;
        var minLen = knowsAround ? 1 : 3;
        if (wanted.Length < minLen)
            return null;

        (string SceneId, TextRange Range, int Around, int WholeWord)? best = null;

        foreach (var sceneId in _order)
        {
            var plain = _plains[sceneId];
            var haystack = plain.Text;
            var pos = 0;
            while (pos <= haystack.Length - wanted.Length)
            {
                var found = haystack.IndexOf(wanted, pos, StringComparison.Ordinal);
                if (found < 0)
                    break;

                var endIdx = found + wanted.Length;
                var around = 0;
                if (beforeNoSpace.Length > 0)
                    around += MatchingSuffixNonSpace(haystack, found, beforeNoSpace);
                if (afterNoSpace.Length > 0)
                    around += MatchingPrefixNonSpace(haystack, endIdx, afterNoSpace);

                var wholeBefore = found == 0 || !char.IsLetterOrDigit(haystack[found - 1]);
                var wholeAfter = endIdx >= haystack.Length || !char.IsLetterOrDigit(haystack[endIdx]);
                var wholeWord = (wholeBefore && wholeAfter) ? 1 : 0;

                var startUtf16 = plain.Starts[found];
                var endUtf16 = plain.Ends[endIdx - 1];
                var range = new TextRange(startUtf16, endUtf16 - startUtf16);

                if (best is null || around > best.Value.Around || (around == best.Value.Around && wholeWord > best.Value.WholeWord))
                    best = (sceneId, range, around, wholeWord);

                pos = found + 1;
            }
        }

        if (best is null)
            return null;
        if (knowsAround && wanted.Length < Telling && best.Value.Around < EnoughAround)
            return null;

        return (best.Value.SceneId, best.Value.Range);
    }

    private static string StripSpaces(string s) => s.Replace(" ", string.Empty, StringComparison.Ordinal);

    private static int MatchingSuffixNonSpace(string haystack, int endPos, string beforeNoSpace)
    {
        var count = 0;
        var hi = endPos - 1;
        var bi = beforeNoSpace.Length - 1;
        while (hi >= 0 && bi >= 0)
        {
            if (haystack[hi] == ' ')
            {
                hi--;
                continue;
            }
            if (haystack[hi] != beforeNoSpace[bi])
                break;
            count++;
            hi--;
            bi--;
        }
        return count;
    }

    private static int MatchingPrefixNonSpace(string haystack, int startPos, string afterNoSpace)
    {
        var count = 0;
        var hi = startPos;
        var ai = 0;
        while (hi < haystack.Length && ai < afterNoSpace.Length)
        {
            if (haystack[hi] == ' ')
            {
                hi++;
                continue;
            }
            if (haystack[hi] != afterNoSpace[ai])
                break;
            count++;
            hi++;
            ai++;
        }
        return count;
    }

    private sealed class Plain
    {
        private static readonly Regex CommentSpanRegex = new(@"\{>>[^\n]*?<<\}", RegexOptions.Compiled);

        public string Text { get; }
        public List<int> Starts { get; } = [];
        public List<int> Ends { get; } = [];

        public Plain(string source, bool skipMarkup)
        {
            var sb = new StringBuilder(source.Length);
            var skipRanges = skipMarkup
                ? CommentSpanRegex.Matches(source).Select(m => (Start: m.Index, End: m.Index + m.Length)).ToList()
                : [];
            var skipIdx = 0;

            var i = 0;
            while (i < source.Length)
            {
                if (skipMarkup)
                {
                    while (skipIdx < skipRanges.Count && skipRanges[skipIdx].End <= i)
                        skipIdx++;
                    if (skipIdx < skipRanges.Count && i >= skipRanges[skipIdx].Start && i < skipRanges[skipIdx].End)
                    {
                        i = skipRanges[skipIdx].End;
                        continue;
                    }
                    if (source.AsSpan(i).StartsWith("{==", StringComparison.Ordinal) ||
                        source.AsSpan(i).StartsWith("==}", StringComparison.Ordinal))
                    {
                        i += 3;
                        continue;
                    }
                }

                // Read next text element (grapheme cluster) with exact UTF-16 span
                var elemLen = StringInfo.GetNextTextElementLength(source, i);
                if (elemLen <= 0) elemLen = 1;
                var elemStart = i;
                var elemEnd = i + elemLen;
                var ch = source[i];
                i = elemEnd;

                if (skipMarkup && elemLen == 1 && ch is '*' or '_')
                    continue;
                if (elemLen == 1 && ch == '\u00AD') // soft hyphen
                    continue;

                // Collapse contiguous "--" in prose to a single '-'
                if (skipMarkup && elemLen == 1 && ch == '-' && i < source.Length && source[i] == '-')
                {
                    var dashEnd = i + 1;
                    i = dashEnd;
                    AppendChar(sb, '-', elemStart, dashEnd);
                    continue;
                }

                if (elemLen == 1 && ch == '…')
                {
                    AppendChar(sb, '.', elemStart, elemEnd);
                    AppendChar(sb, '.', elemStart, elemEnd);
                    AppendChar(sb, '.', elemStart, elemEnd);
                    continue;
                }

                if (char.IsWhiteSpace(ch))
                {
                    if (sb.Length > 0 && sb[^1] != ' ')
                        AppendChar(sb, ' ', elemStart, elemEnd);
                    continue;
                }

                if (elemLen == 1)
                {
                    var mapped = ch switch
                    {
                        '„' or '“' or '”' or '»' or '«' => '"',
                        '‚' or '‘' or '’' or '›' or '‹' => '\'',
                        '–' or '—' or '‑' or '-' => '-',
                        _ => char.ToLowerInvariant(ch)
                    };
                    AppendChar(sb, mapped, elemStart, elemEnd);
                }
                else
                {
                    var lowered = source[elemStart..elemEnd].ToLowerInvariant();
                    foreach (var lc in lowered)
                        AppendChar(sb, lc, elemStart, elemEnd);
                }
            }

            // Trim trailing space
            while (sb.Length > 0 && sb[^1] == ' ')
            {
                sb.Length--;
                Starts.RemoveAt(Starts.Count - 1);
                Ends.RemoveAt(Ends.Count - 1);
            }

            Text = sb.ToString();
        }

        private void AppendChar(StringBuilder sb, char c, int utf16Start, int utf16End)
        {
            sb.Append(c);
            Starts.Add(utf16Start);
            Ends.Add(utf16End);
        }
    }
}

public sealed class CommentPlacement
{
    public Dictionary<string, string> Texts { get; }
    public List<int> Placed { get; } = [];
    public List<int> Missing { get; } = [];
    public (string SceneId, TextRange Range)? Last { get; }

    public CommentPlacement(
        IReadOnlyList<WordComment> comments,
        IReadOnlyDictionary<int, SurroundingContext> surroundings,
        IEnumerable<(string SceneId, string Text)> scenes)
    {
        var list = scenes.ToList();
        Texts = list.ToDictionary(s => s.SceneId, s => s.Text, StringComparer.Ordinal);
        var finder = new PassageFinder(list);

        for (var i = 0; i < comments.Count; i++)
        {
            var c = comments[i];
            if (c.Placed) continue;

            surroundings.TryGetValue(i, out var ctx);
            var hit = finder.Find(c.Anchor, ctx);
            if (hit is null)
            {
                Missing.Add(i);
                continue;
            }

            var (sceneId, range) = hit.Value;
            var current = Texts[sceneId];
            var (from, to, replacement) = CriticMarkup.Placing(c.Text, c.Author, range.Start, range.End, current);
            var updated = string.Concat(current.AsSpan(0, from), replacement, current.AsSpan(to));
            Texts[sceneId] = updated;
            finder.Update(sceneId, updated);
            Placed.Add(i);
            Last = (sceneId, new TextRange(from, replacement.Length));
        }
    }
}
