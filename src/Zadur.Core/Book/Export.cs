using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;
using Zadur.Core.Model;

namespace Zadur.Core.Books;

public enum ExportFormat
{
    PdfManuscript,
    PdfBook,
    Epub,
    Docx,
    Odt,
    Markdown
}

public static class ExportFormatExtensions
{
    public static string Label(this ExportFormat format) => format switch
    {
        ExportFormat.PdfManuscript => "PDF – Manuskript",
        ExportFormat.PdfBook => "PDF – Buch",
        ExportFormat.Epub => "ePUB",
        ExportFormat.Docx => "Word (.docx)",
        ExportFormat.Odt => "OpenDocument (.odt)",
        ExportFormat.Markdown => "Markdown (zusammengeführt)",
        _ => "Markdown"
    };

    public static string Detail(this ExportFormat format) => format switch
    {
        ExportFormat.PdfManuscript => "A4, Times 12 pt, großer Zeilenabstand, Kopfzeile mit Name, Titel und Seite – zum Ausdrucken und Anmerken.",
        ExportFormat.PdfBook => "Buchsatz 13,5 × 21 cm, Blocksatz mit Silbentrennung, Kolumnentitel, Kapitel auf rechten Seiten.",
        ExportFormat.Epub => "E-Book mit Inhaltsverzeichnis, Cover und deinem Stylesheet.",
        ExportFormat.Docx => "Für Word und LibreOffice; Kommentare können als Word-Kommentare mit.",
        ExportFormat.Odt => "Für LibreOffice und andere Textverarbeitungen.",
        ExportFormat.Markdown => "Alle Szenen in einer Datei, mit Kapitelüberschriften.",
        _ => string.Empty
    };

    public static string FileExtension(this ExportFormat format) => format switch
    {
        ExportFormat.PdfManuscript or ExportFormat.PdfBook => "pdf",
        ExportFormat.Epub => "epub",
        ExportFormat.Docx => "docx",
        ExportFormat.Odt => "odt",
        ExportFormat.Markdown => "md",
        _ => "md"
    };

    public static string TagName(this ExportFormat format) => format switch
    {
        ExportFormat.PdfManuscript => "pdf-manuskript",
        ExportFormat.PdfBook => "pdf-buch",
        ExportFormat.Epub => "epub",
        ExportFormat.Docx => "docx",
        ExportFormat.Odt => "odt",
        ExportFormat.Markdown => "markdown",
        _ => "markdown"
    };

    public static bool NeedsTypst(this ExportFormat format) => format is ExportFormat.PdfManuscript or ExportFormat.PdfBook;
    public static bool NeedsPandoc(this ExportFormat format) => format != ExportFormat.Markdown;
    public static bool SupportsWordComments(this ExportFormat format) => format is ExportFormat.Docx or ExportFormat.Odt;
}

public enum ExportQuotes
{
    Guillemets,
    De,
    En,
    Keep
}

public static class ExportQuotesExtensions
{
    public static ExportQuotes FromQuoteStyle(QuoteStyle style) => style switch
    {
        QuoteStyle.Guillemets => ExportQuotes.Guillemets,
        QuoteStyle.De => ExportQuotes.De,
        QuoteStyle.En => ExportQuotes.En,
        _ => ExportQuotes.Guillemets
    };

    public static QuoteStyle? ToQuoteStyle(this ExportQuotes q) => q switch
    {
        ExportQuotes.Guillemets => QuoteStyle.Guillemets,
        ExportQuotes.De => QuoteStyle.De,
        ExportQuotes.En => QuoteStyle.En,
        _ => null
    };

    public static string Label(this ExportQuotes q) => q.ToQuoteStyle()?.Label() ?? "unverändert";

    public static string ApplyTypography(string text, ExportQuotes quotes)
    {
        var style = quotes.ToQuoteStyle();
        return style is null ? text : Typography.Quotes(Typography.DashesAndEllipses(text), style.Value);
    }
}

public sealed record ExportOptions(
    ExportFormat Format,
    ExportQuotes Quotes = ExportQuotes.Guillemets,
    bool CommentsAsAnnotations = false,
    bool SceneTitles = false);

public sealed record ExportStamp(string Commit, DateTimeOffset Date, string VersionName, int Words)
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public string ShortCommit => Commit.Length >= 7 ? Commit[..7] : Commit;
    public int Year => Date.LocalDateTime.Year;
    public string DateText => Date.LocalDateTime.ToString("d. MMMM yyyy", German);

    public string Line
    {
        get
        {
            var version = VersionName == "Hauptfassung" ? string.Empty : $" ({VersionName})";
            return $"Fassung {ShortCommit}{version} vom {DateText}";
        }
    }
}

public static partial class CombinedMarkdown
{
    public enum Target { Typst, Html, WordProcessor, Markdown }

    [GeneratedRegex(@"\{==([^\n]*?)==\}\{>>([^\n]*?)<<\}|\{>>([^\n]*?)<<\}")]
    private static partial Regex CriticRegex();

    [GeneratedRegex(@"^@([^:]{1,40}):\s*")]
    private static partial Regex AuthorPrefixRegex();

    public static Target TargetFor(ExportFormat format) => format switch
    {
        ExportFormat.PdfManuscript or ExportFormat.PdfBook => Target.Typst,
        ExportFormat.Epub => Target.Html,
        ExportFormat.Docx or ExportFormat.Odt => Target.WordProcessor,
        _ => Target.Markdown
    };

    public static string Build(Book book, ExportOptions options, ExportStamp stamp, IReadOnlyDictionary<string, string>? extra = null)
    {
        var target = TargetFor(options.Format);
        var blocks = new List<string> { BuildMetadata(book.Manifest, options, stamp, extra) };
        var commentId = 0;
        var hasParts = book.Manifest.Structure.Any(n => n.IsPart);

        string Prose(string body)
        {
            var typed = ExportQuotesExtensions.ApplyTypography(body, options.Quotes);
            return options.CommentsAsAnnotations && target == Target.WordProcessor
                ? ConvertToAnnotations(typed, book.Manifest.Authors.FirstOrDefault() ?? "Zadur", ref commentId)
                : TextStats.StripComments(typed);
        }

        void AddPageBlocks(BookPage page)
        {
            SceneFile scene;
            try { scene = book.ReadScene(page.SceneId); }
            catch { return; }

            var body = scene.Body.Trim();
            if (string.IsNullOrEmpty(body)) return;

            var kind = page.PageKind;
            var title = scene.Title ?? (kind == PageKind.Page ? null : kind.Title(book.Manifest.Language));
            if (kind.HasHeading() && title is not null)
            {
                var epubType = kind.EpubType() is { } et ? $" epub:type={et}" : "";
                var attrs = target == Target.Markdown ? " {.unnumbered}" : $" {{.unnumbered .zadur-page{epubType}}}";
                blocks.Add($"# {EscapeHeading(title)}{attrs}");
                blocks.Add(Prose(body));
            }
            else
            {
                var divName = kind.HasHeading() ? "untitled" : kind.ToYamlValue();
                var label = (title ?? kind.Title(book.Manifest.Language)).Replace("\"", "'", StringComparison.Ordinal);
                blocks.Add($"::: {{.zadur-{divName} title=\"{label}\"}}");
                blocks.Add(Prose(body));
                blocks.Add(":::");
            }
        }

        if (target == Target.WordProcessor)
        {
            blocks.Add("::: {custom-style=\"Impressum\"}");
            blocks.Add(MarkdownLines(book.Manifest.RightsStatement(stamp.Year)));
            blocks.Add(BookLicense.Statement(book.Manifest.License, book.Manifest.Language));
            blocks.Add(":::");
        }

        foreach (var frontPage in book.Manifest.Front) AddPageBlocks(frontPage);

        void AddChapterBlocks(Chapter chapter, int level)
        {
            blocks.Add($"{new string('#', level)} {EscapeHeading(chapter.Title)}");
            var first = true;
            foreach (var sid in chapter.SceneIds)
            {
                SceneFile scene;
                try { scene = book.ReadScene(sid); }
                catch { continue; }

                var body = scene.Body.Trim();
                if (string.IsNullOrEmpty(body) && scene.Title is null) continue;
                if (!first) blocks.Add(SceneBreak(target));
                first = false;

                if (options.SceneTitles && !string.IsNullOrWhiteSpace(scene.Title))
                    blocks.Add($"{new string('#', level + 1)} {EscapeHeading(scene.Title)} {{.unnumbered .scene-title}}");
                blocks.Add(Prose(body));
            }
        }

        foreach (var node in book.Manifest.Structure)
        {
            if (node.Chapter is not null)
            {
                AddChapterBlocks(node.Chapter, hasParts ? 2 : 1);
            }
            else if (node.Part is not null)
            {
                blocks.Add($"# {EscapeHeading(node.Part.Title)} {{.part}}");
                foreach (var ch in node.Part.Chapters)
                    AddChapterBlocks(ch, 2);
            }
        }

        foreach (var backPage in book.Manifest.Back) AddPageBlocks(backPage);

        if (target == Target.Html)
        {
            blocks.Add("# Über diese Ausgabe {.unnumbered .colophon}");
            blocks.Add(MarkdownLines(book.Manifest.RightsStatement(stamp.Year)));
            blocks.Add(BookLicense.Statement(book.Manifest.License, book.Manifest.Language));
            blocks.Add(stamp.Line + ". Gesetzt mit Zadur.");
        }

        return string.Join("\n\n", blocks) + "\n";
    }

    public static string BuildMetadata(
        Manifest manifest,
        ExportOptions options,
        ExportStamp stamp,
        IReadOnlyDictionary<string, string>? extra = null)
    {
        var de = CultureInfo.GetCultureInfo("de-DE");
        var langParts = manifest.Language.Split('-', StringSplitOptions.RemoveEmptyEntries);
        var root = new YamlMappingNode();

        root.Add(YamlHelpers.Plain("title"), YamlHelpers.Quoted(manifest.Title));
        var authorsSeq = new YamlSequenceNode();
        foreach (var a in manifest.Authors) authorsSeq.Add(YamlHelpers.Quoted(a));
        root.Add(YamlHelpers.Plain("author"), authorsSeq);
        root.Add(YamlHelpers.Plain("lang"), YamlHelpers.Quoted(manifest.Language));
        root.Add(YamlHelpers.Plain("typst-lang"), YamlHelpers.Quoted((langParts.FirstOrDefault() ?? "de").ToLowerInvariant()));
        if (langParts.Length > 1)
            root.Add(YamlHelpers.Plain("typst-region"), YamlHelpers.Quoted(langParts[1].ToUpperInvariant()));

        root.Add(YamlHelpers.Plain("zadur-version"), YamlHelpers.Quoted(stamp.ShortCommit));
        root.Add(YamlHelpers.Plain("zadur-version-line"), YamlHelpers.Quoted(stamp.Line));
        root.Add(YamlHelpers.Plain("zadur-date"), YamlHelpers.Quoted(stamp.DateText));
        root.Add(YamlHelpers.Plain("zadur-words"), YamlHelpers.Quoted(stamp.Words.ToString("N0", de)));
        root.Add(YamlHelpers.Plain("zadur-year"), YamlHelpers.Quoted((manifest.Year ?? stamp.Year).ToString(CultureInfo.InvariantCulture)));
        root.Add(YamlHelpers.Plain("zadur-rights"), YamlHelpers.Quoted(MarkdownLines(manifest.RightsStatement(stamp.Year))));
        root.Add(YamlHelpers.Plain("zadur-license"), YamlHelpers.Quoted(BookLicense.Statement(manifest.License, manifest.Language)));

        if (options.Format == ExportFormat.Epub)
        {
            var rightsFlat = manifest.RightsStatement(stamp.Year).Replace("\n", " · ", StringComparison.Ordinal);
            root.Add(YamlHelpers.Plain("rights"), YamlHelpers.Quoted(rightsFlat + " · " + BookLicense.Statement(manifest.License, manifest.Language, link: false)));
            root.Add(YamlHelpers.Plain("description"), YamlHelpers.Quoted(stamp.Line));
        }

        if (options.Quotes == ExportQuotes.Keep)
            root.Add(YamlHelpers.Plain("zadur-keep-quotes"), YamlHelpers.Quoted("true"));
        if (options.Format is ExportFormat.Docx or ExportFormat.Odt)
            root.Add(YamlHelpers.Plain("date"), YamlHelpers.Quoted(stamp.Line));

        if (extra is not null)
        {
            foreach (var kv in extra.OrderBy(p => p.Key, StringComparer.Ordinal))
                root.Add(YamlHelpers.Plain(kv.Key), YamlHelpers.Quoted(kv.Value));
        }

        return "---\n" + YamlHelpers.EmitNode(root) + "---";
    }

    private static string MarkdownLines(string text)
    {
        var lines = text.Replace("\r\n", "\n")
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrEmpty(l));
        return string.Join("\\\n", lines);
    }

    private static string SceneBreak(Target target) => target switch
    {
        Target.Typst => "```{=typst}\n#scenebreak()\n```",
        Target.Html => "```{=html}\n<p class=\"scene-break\">⁂</p>\n```",
        Target.WordProcessor => "::: {custom-style=\"Szenenwechsel\"}\n\\#\n:::",
        _ => "* * *"
    };

    private static string EscapeHeading(string text) =>
        text.Replace("{", "\\{", StringComparison.Ordinal).Replace("#", "\\#", StringComparison.Ordinal);

    private static string ConvertToAnnotations(string text, string fallbackAuthor, ref int nextId)
    {
        var sb = new StringBuilder();
        var last = 0;
        var date = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        foreach (Match m in CriticRegex().Matches(text))
        {
            sb.Append(text, last, m.Index - last);
            var highlighted = m.Groups[1].Success ? m.Groups[1].Value : string.Empty;
            var comment = (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim();
            var author = fallbackAuthor;
            var am = AuthorPrefixRegex().Match(comment);
            if (am.Success)
            {
                author = am.Groups[1].Value.Trim();
                comment = comment[am.Length..];
            }

            var id = nextId++;
            var escComment = comment.Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal);
            var escAuthor = author.Replace("\"", "'", StringComparison.Ordinal);
            sb.Append($"[{escComment}]{{.comment-start id=\"{id}\" author=\"{escAuthor}\" date=\"{date}\"}}");
            sb.Append(highlighted);
            sb.Append($"[]{{.comment-end id=\"{id}\"}}");
            last = m.Index + m.Length;
        }

        sb.Append(text, last, text.Length - last);
        return TextStats.StripComments(sb.ToString());
    }
}
