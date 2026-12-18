using System.Globalization;
using System.Text;

namespace Zadur.Core.Model;

public static class WordDiff
{
    public enum SegmentKind
    {
        Same,
        Inserted,
        Removed
    }

    public sealed record Segment(SegmentKind Kind, string Text);

    public sealed record Summary(int InsertedWords, int RemovedWords);

    private enum TokenClass { Word, Space, Other }

    public static List<Segment> Diff(string oldText, string newText)
    {
        var a = Tokenize(oldText);
        var b = Tokenize(newText);

        var ops = ComputeMyers(a, b);
        var segments = new List<Segment>();

        foreach (var (kind, token) in ops)
        {
            if (segments.Count > 0 && segments[^1].Kind == kind)
                segments[^1] = segments[^1] with { Text = segments[^1].Text + token };
            else
                segments.Add(new Segment(kind, token));
        }

        return segments;
    }

    public static Summary Summarize(IEnumerable<Segment> segments)
    {
        var inserted = 0;
        var removed = 0;
        foreach (var s in segments)
        {
            if (s.Kind == SegmentKind.Inserted) inserted += TextStats.Words(s.Text);
            else if (s.Kind == SegmentKind.Removed) removed += TextStats.Words(s.Text);
        }
        return new Summary(inserted, removed);
    }

    internal static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrEmpty(text))
            return tokens;

        var enumerator = StringInfo.GetTextElementEnumerator(text);
        var current = new StringBuilder();
        TokenClass? currentClass = null;

        while (enumerator.MoveNext())
        {
            var elem = enumerator.GetTextElement();
            var cls = Classify(elem);
            if (cls == TokenClass.Other)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    currentClass = null;
                }
                tokens.Add(elem);
            }
            else if (currentClass == cls)
            {
                current.Append(elem);
            }
            else
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                current.Append(elem);
                currentClass = cls;
            }
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        return tokens;
    }

    private static TokenClass Classify(string grapheme)
    {
        var rune = Rune.GetRuneAt(grapheme, 0);
        if (Rune.IsLetter(rune) || Rune.IsNumber(rune)) return TokenClass.Word;
        if (Rune.IsWhiteSpace(rune)) return TokenClass.Space;
        return TokenClass.Other;
    }

    /// <summary>
    /// Standard Myers O((N+M)D) shortest edit script emitting Removed before Inserted at hunk boundaries.
    /// </summary>
    private static List<(SegmentKind Kind, string Token)> ComputeMyers(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var n = a.Count;
        var m = b.Count;
        var max = n + m;
        if (max == 0) return [];

        // Trim common prefix and suffix for speed on large chapters
        var prefix = 0;
        while (prefix < n && prefix < m && a[prefix] == b[prefix])
            prefix++;

        var suffix = 0;
        while (suffix < n - prefix && suffix < m - prefix && a[n - 1 - suffix] == b[m - 1 - suffix])
            suffix++;

        var midA = a.Skip(prefix).Take(n - prefix - suffix).ToList();
        var midB = b.Skip(prefix).Take(m - prefix - suffix).ToList();

        var result = new List<(SegmentKind, string)>(n + m);
        for (var i = 0; i < prefix; i++)
            result.Add((SegmentKind.Same, a[i]));

        if (midA.Count == 0)
        {
            foreach (var tok in midB) result.Add((SegmentKind.Inserted, tok));
        }
        else if (midB.Count == 0)
        {
            foreach (var tok in midA) result.Add((SegmentKind.Removed, tok));
        }
        else
        {
            result.AddRange(MyersCore(midA, midB));
        }

        for (var i = n - suffix; i < n; i++)
            result.Add((SegmentKind.Same, a[i]));

        return result;
    }

    private static List<(SegmentKind Kind, string Token)> MyersCore(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var n = a.Count;
        var m = b.Count;
        var max = n + m;
        var offset = max;
        var v = new int[2 * max + 1];
        var trace = new List<int[]>();

        for (var d = 0; d <= max; d++)
        {
            trace.Add((int[])v.Clone());
            for (var k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]))
                    x = v[offset + k + 1];
                else
                    x = v[offset + k - 1] + 1;

                var y = x - k;
                while (x < n && y < m && a[x] == b[y])
                {
                    x++;
                    y++;
                }

                v[offset + k] = x;
                if (x >= n && y >= m)
                    return Backtrack(trace, a, b, offset);
            }
        }

        return [];
    }

    private static List<(SegmentKind Kind, string Token)> Backtrack(
        List<int[]> trace, IReadOnlyList<string> a, IReadOnlyList<string> b, int offset)
    {
        var ops = new List<(SegmentKind Kind, string Token)>();
        var x = a.Count;
        var y = b.Count;

        for (var d = trace.Count - 1; d >= 0; d--)
        {
            var v = trace[d];
            var k = x - y;
            int prevK;
            if (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]))
                prevK = k + 1;
            else
                prevK = k - 1;

            var prevX = v[offset + prevK];
            var prevY = prevX - prevK;

            while (x > prevX && y > prevY)
            {
                ops.Add((SegmentKind.Same, a[x - 1]));
                x--;
                y--;
            }

            if (d > 0)
            {
                if (x == prevX)
                    ops.Add((SegmentKind.Inserted, b[prevY]));
                else
                    ops.Add((SegmentKind.Removed, a[prevX]));
            }

            x = prevX;
            y = prevY;
        }

        ops.Reverse();

        // Normalize hunk ordering so Removed precedes Inserted inside each contiguous change hunk
        var normalized = new List<(SegmentKind, string)>(ops.Count);
        var i = 0;
        while (i < ops.Count)
        {
            if (ops[i].Kind == SegmentKind.Same)
            {
                normalized.Add(ops[i]);
                i++;
                continue;
            }
            var removed = new List<(SegmentKind, string)>();
            var inserted = new List<(SegmentKind, string)>();
            while (i < ops.Count && ops[i].Kind != SegmentKind.Same)
            {
                if (ops[i].Kind == SegmentKind.Removed) removed.Add(ops[i]);
                else inserted.Add(ops[i]);
                i++;
            }
            normalized.AddRange(removed);
            normalized.AddRange(inserted);
        }

        return normalized;
    }
}
