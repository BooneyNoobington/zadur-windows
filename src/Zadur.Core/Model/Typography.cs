using System.Text;

namespace Zadur.Core.Model;

public enum QuoteStyle
{
    Guillemets,
    De,
    En
}

public readonly record struct QuoteMarks(char DoubleOpen, char DoubleClose, char SingleOpen, char SingleClose);

public static class QuoteStyleExtensions
{
    public static string ToYamlValue(this QuoteStyle style) => style switch
    {
        QuoteStyle.Guillemets => "guillemets",
        QuoteStyle.De => "de",
        QuoteStyle.En => "en",
        _ => "guillemets"
    };

    public static QuoteStyle? ParseQuoteStyle(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "guillemets" => QuoteStyle.Guillemets,
        "de" => QuoteStyle.De,
        "en" => QuoteStyle.En,
        _ => null
    };

    public static QuoteStyle StandardForLanguage(string language) =>
        language.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase)
            ? QuoteStyle.En
            : QuoteStyle.Guillemets;

    public static QuoteMarks Marks(this QuoteStyle style) => style switch
    {
        QuoteStyle.Guillemets => new('»', '«', '›', '‹'),
        QuoteStyle.De => new('„', '“', '‚', '‘'),
        QuoteStyle.En => new('“', '”', '‘', '’'),
        _ => new('»', '«', '›', '‹')
    };

    public static string Sample(this QuoteStyle style)
    {
        var m = style.Marks();
        return $"{m.DoubleOpen}…{m.DoubleClose}";
    }

    public static string Label(this QuoteStyle style) => style switch
    {
        QuoteStyle.Guillemets => "»…«  ›…‹ (Buchdruck)",
        QuoteStyle.De => "„…“  ‚…‘ (Deutsch)",
        QuoteStyle.En => "“…”  ‘…’ (Englisch)",
        _ => "»…«  ›…‹"
    };
}

public static class Typography
{
    private const char Apostrophe = '’';
    private static readonly char[] DoubleMarks = ['"', '„', '“', '”', '»', '«'];
    private static readonly char[] SingleMarks = ['\'', '‚', '‘', '’', '›', '‹'];
    private const string OpeningPunctuation = "([{–—-/>";

    public static string Quotes(string text, QuoteStyle style)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var marks = style.Marks();
        var chars = text.ToCharArray();
        var output = new List<char>(chars.Length);
        var singleOpen = false;

        for (var i = 0; i < chars.Length; i++)
        {
            var ch = chars[i];
            if (ch == '\n')
            {
                singleOpen = false;
                output.Add(ch);
                continue;
            }

            if (Array.IndexOf(DoubleMarks, ch) >= 0)
            {
                var prev = SignificantBefore(output);
                output.Add(Opens(prev, marks) ? marks.DoubleOpen : marks.DoubleClose);
                continue;
            }

            if (Array.IndexOf(SingleMarks, ch) >= 0)
            {
                var lastOut = output.Count > 0 ? output[^1] : (char?)null;
                var next = i + 1 < chars.Length ? chars[i + 1] : (char?)null;

                // 1. Inside a word (e.g. geht's)
                if (IsWordChar(lastOut) && IsWordChar(next))
                {
                    output.Add(Apostrophe);
                    continue;
                }

                // 2. Opening context -> check if a closing single quote appears later in this paragraph
                var prev = SignificantBefore(output);
                if (Opens(prev, marks))
                {
                    if (ClosesLater(chars, i))
                    {
                        output.Add(marks.SingleOpen);
                        singleOpen = true;
                    }
                    else
                    {
                        output.Add(Apostrophe);
                    }
                    continue;
                }

                // 3. Matching an open single quote
                if (singleOpen)
                {
                    output.Add(marks.SingleClose);
                    singleOpen = false;
                    continue;
                }

                // 4. After a word with no single quote open (e.g. Andreas')
                if (IsWordChar(lastOut))
                {
                    output.Add(Apostrophe);
                    continue;
                }

                // 5. Fallback closing single mark
                output.Add(marks.SingleClose);
                continue;
            }

            output.Add(ch);
        }

        return new string(output.ToArray());
    }

    public static int Changes(string original, string converted)
    {
        var len = Math.Min(original.Length, converted.Length);
        var diff = Math.Abs(original.Length - converted.Length);
        for (var i = 0; i < len; i++)
        {
            if (original[i] != converted[i])
                diff++;
        }
        return diff;
    }

    public static string DashesAndEllipses(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var step1 = text.Replace("...", "…", StringComparison.Ordinal);
        var sb = new StringBuilder(step1.Length);
        for (var i = 0; i < step1.Length; i++)
        {
            if (i + 1 < step1.Length && step1[i] == '-' && step1[i + 1] == '-')
            {
                var beforeOk = i == 0 || char.IsWhiteSpace(step1[i - 1]);
                var afterOk = i + 2 >= step1.Length || char.IsWhiteSpace(step1[i + 2]);
                if (beforeOk && afterOk)
                {
                    sb.Append('–');
                    i++;
                    continue;
                }
            }
            sb.Append(step1[i]);
        }
        return sb.ToString();
    }

    private static char? SignificantBefore(List<char> output)
    {
        for (var i = output.Count - 1; i >= 0; i--)
        {
            var c = output[i];
            if (c is '*' or '_')
                continue;
            return c;
        }
        return null;
    }

    private static char? SignificantBeforeIndex(char[] chars, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            var c = chars[i];
            if (c is '*' or '_')
                continue;
            return c;
        }
        return null;
    }

    private static bool IsOpeningContext(char? prev) =>
        prev is null || char.IsWhiteSpace(prev.Value) || OpeningPunctuation.Contains(prev.Value);

    private static bool Opens(char? prev, QuoteMarks marks) =>
        IsOpeningContext(prev) || prev == marks.DoubleOpen || prev == marks.SingleOpen;

    private static bool IsWordChar(char? c) => c is not null && (char.IsLetter(c.Value) || char.IsDigit(c.Value));

    private static bool ClosesLater(char[] chars, int afterIndex)
    {
        for (var j = afterIndex + 1; j < chars.Length; j++)
        {
            var c = chars[j];
            if (c == '\n')
                return false;

            if (Array.IndexOf(SingleMarks, c) < 0)
                continue;

            var prev = j > 0 ? chars[j - 1] : (char?)null;
            var next = j + 1 < chars.Length ? chars[j + 1] : (char?)null;
            if (IsWordChar(prev) && IsWordChar(next))
                continue;

            var prevSig = SignificantBeforeIndex(chars, j);
            var opening = IsOpeningContext(prevSig) ||
                          (prevSig is not null && Array.IndexOf(DoubleMarks, prevSig.Value) >= 0 && IsWordChar(next));
            return !opening;
        }
        return false;
    }
}

public sealed record QuoteConversion(QuoteStyle Style, int Marks, int Scenes, bool AfterChange)
{
    public static QuoteConversion? TryCreate(QuoteStyle style, IEnumerable<string> texts, bool afterChange = false)
    {
        var totalMarks = 0;
        var changedScenes = 0;
        foreach (var text in texts)
        {
            var converted = Typography.Quotes(text, style);
            var delta = Typography.Changes(text, converted);
            if (delta > 0)
            {
                totalMarks += delta;
                changedScenes++;
            }
        }
        return totalMarks == 0 ? null : new QuoteConversion(style, totalMarks, changedScenes, afterChange);
    }

    public static string Converted(string text, QuoteStyle style) => Typography.Quotes(text, style);

    public string Question =>
        $"Anführungszeichen im ganzen Buch auf {Style.Sample()} umstellen?";

    public string Explanation =>
        $"{Marks} {(Marks == 1 ? "Zeichen" : "Zeichen")} in {Scenes} {(Scenes == 1 ? "Szene" : "Szenen")} " +
        "werden angeglichen. Vorher legt Zadur einen Schnappschuss an; in der offenen Szene macht Strg+Z die Änderung rückgängig.";

    public string Declining => AfterChange ? "Nur beim Tippen" : "Abbrechen";

    public static string Done(int marks, int scenes) =>
        $"{marks} Anführungszeichen in {scenes} {(scenes == 1 ? "Szene" : "Szenen")} angeglichen.";

    public static string NothingToDo(QuoteStyle style) =>
        $"Alle Anführungszeichen entsprechen bereits {style.Sample()}.";
}
