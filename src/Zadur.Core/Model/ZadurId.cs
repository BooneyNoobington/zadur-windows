using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Zadur.Core.Model;

public static class ZadurId
{
    private const string Alphabet = "0123456789abcdefghijklmnopqrstuvwxyz";

    public static string Make(string prefix = "", ISet<string>? avoiding = null)
    {
        Span<byte> buf = stackalloc byte[6];
        Span<char> chars = stackalloc char[6];
        while (true)
        {
            RandomNumberGenerator.Fill(buf);
            for (var i = 0; i < 6; i++)
                chars[i] = Alphabet[buf[i] % Alphabet.Length];

            var candidate = prefix + new string(chars);
            if (avoiding is null || !avoiding.Contains(candidate))
                return candidate;
        }
    }
}

public static partial class TextStats
{
    // CriticMarkup comments and highlight delimiters (single-line constructs)
    [GeneratedRegex(@"\{>>[^\n]*?<<\}")]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"\{==|==\}")]
    private static partial Regex HighlightDelimRegex();

    // Word tokens matching UAX #29-style prose words (letters/digits with optional internal apostrophes/hyphens like geht's / E-Mail)
    [GeneratedRegex(@"[\p{L}\p{N}]+(?:['’\-][\p{L}\p{N}]+)*")]
    private static partial Regex WordRegex();

    public static string StripComments(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        var withoutComments = CommentRegex().Replace(text, string.Empty);
        return HighlightDelimRegex().Replace(withoutComments, string.Empty);
    }

    public static int Words(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;
        var prose = StripComments(text);
        return WordRegex().Count(prose);
    }

    public static string Opening(string text, int words = 7)
    {
        if (string.IsNullOrEmpty(text) || words <= 0)
            return string.Empty;

        var prose = StripComments(text);
        var collected = new List<string>(words);
        foreach (Match match in WordRegex().Matches(prose))
        {
            collected.Add(match.Value);
            if (collected.Count >= words)
                break;
        }

        return collected.Count == 0 ? string.Empty : string.Join(" ", collected) + "…";
    }
}

public static class Snapshots
{
    public const string Prefix = "refs/crea/snapshots/";
    public const string LegacyPrefix = "refs/stet/snapshots/";

    public static string Ref(string device) => Prefix + device;

    public static string Message(string device) => $"Schnappschuss\n\nCrea-Snapshot: {device}\n";
}

public static class Slug
{
    private const string Forbidden = "~^:?*[]\\@{}/.\"'`!$&()<>|;,#%";

    public static string Make(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormC);
        var tokens = new List<string>();
        var current = new StringBuilder();

        foreach (var ch in normalized)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            if (char.IsControl(ch) || Forbidden.Contains(ch))
                continue;

            current.Append(ch);
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        var joined = string.Join("-", tokens);
        while (joined.Contains("--", StringComparison.Ordinal))
            joined = joined.Replace("--", "-", StringComparison.Ordinal);

        joined = joined.Trim('-');
        return string.IsNullOrEmpty(joined) ? "experiment" : joined;
    }
}
