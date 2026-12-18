using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zadur.Core.Model;

public sealed class BookSummary
{
    public sealed record SceneInfo(string Title, int Words);
    public sealed record ChapterInfo(string Title, string? Part, List<SceneInfo> Scenes, int Words);

    public string Title { get; init; } = string.Empty;
    public List<string> Authors { get; init; } = [];
    public string Language { get; init; } = "de";
    public List<ChapterInfo> Chapters { get; init; } = [];
    public string? CoverPath { get; init; }
    public string Opening { get; init; } = string.Empty;
    public int TotalWords { get; init; }
    public int SceneCount { get; init; }

    public static BookSummary Read(string bookDir)
    {
        var manifestPath = Path.Combine(bookDir, Manifest.FileName);
        if (!File.Exists(manifestPath))
            throw new ManifestException($"„{Path.GetFileName(bookDir)}“ ist kein Zadur-Buch.");

        var manifest = Manifest.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
        var chapters = new List<ChapterInfo>();
        var totalWords = 0;
        var sceneCount = 0;
        var openingParts = new List<string>();
        var openingWords = 0;

        void ReadChapter(Chapter ch, string? partTitle)
        {
            var scenes = new List<SceneInfo>();
            var chWords = 0;
            foreach (var sid in ch.SceneIds)
            {
                var path = Path.Combine(bookDir, SceneFile.Folder, sid + ".md");
                if (!File.Exists(path)) continue;
                var scene = SceneFile.Parse(sid, File.ReadAllText(path, Encoding.UTF8));
                var words = TextStats.Words(scene.Body);
                scenes.Add(new SceneInfo(scene.DisplayTitle, words));
                chWords += words;
                totalWords += words;
                sceneCount++;

                if (openingWords < 450 && !string.IsNullOrWhiteSpace(scene.Body))
                {
                    openingParts.Add(scene.Body.Trim());
                    openingWords += words;
                }
            }
            chapters.Add(new ChapterInfo(ch.Title, partTitle, scenes, chWords));
        }

        foreach (var node in manifest.Structure)
        {
            if (node.Chapter is not null)
                ReadChapter(node.Chapter, null);
            else if (node.Part is not null)
                foreach (var ch in node.Part.Chapters)
                    ReadChapter(ch, node.Part.Title);
        }

        return new BookSummary
        {
            Title = manifest.Title,
            Authors = manifest.Authors,
            Language = manifest.Language,
            Chapters = chapters,
            CoverPath = CoverFile.CoverPath(bookDir, manifest),
            Opening = string.Join("\n\n* * *\n\n", openingParts),
            TotalWords = totalWords,
            SceneCount = sceneCount
        };
    }
}

public static partial class MarkdownSnippet
{
    [GeneratedRegex(@"^\s*([-*_])(\s*\1){2,}\s*$")]
    private static partial Regex SceneBreakRegex();

    [GeneratedRegex(@"^#{1,6}\s+(.*)$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex BoldRegex();

    [GeneratedRegex(@"(?<!\*)\*(?!\*)(.+?)(?<!\*)\*(?!\*)|_(.+?)_")]
    private static partial Regex ItalicRegex();

    public static string EscapeHtml(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);

    public static string ToHtml(string markdown, int wordLimit = 350)
    {
        var stripped = TextStats.StripComments(YamlHelpers.NormalizeLf(markdown));
        var paragraphs = stripped.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sb = new StringBuilder();
        var used = 0;

        foreach (var para in paragraphs)
        {
            if (used >= wordLimit)
            {
                sb.AppendLine("<p class=\"more\">…</p>");
                break;
            }

            if (SceneBreakRegex().IsMatch(para))
            {
                sb.AppendLine("<p class=\"break\">⁂</p>");
                continue;
            }

            var hm = HeadingRegex().Match(para);
            if (hm.Success)
            {
                sb.Append("<h3>").Append(Inline(hm.Groups[1].Value)).AppendLine("</h3>");
                continue;
            }

            used += TextStats.Words(para);
            sb.Append("<p>").Append(Inline(para.Replace("\n", " "))).AppendLine("</p>");
        }

        return sb.ToString();
    }

    private static string Inline(string text)
    {
        var escaped = EscapeHtml(text);
        escaped = BoldRegex().Replace(escaped, "<strong>$1</strong>");
        escaped = ItalicRegex().Replace(escaped, m => $"<em>{(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)}</em>");
        return escaped;
    }
}

public static class BookPreviewHtml
{
    public static string Render(BookSummary summary, string? coverSource = null, int openingWords = 350)
    {
        var de = CultureInfo.GetCultureInfo("de-DE");
        var authors = string.Join(", ", summary.Authors);
        var sb = new StringBuilder();
        sb.AppendLine("<!doctype html>");
        sb.AppendLine($"<html lang=\"{MarkdownSnippet.EscapeHtml(summary.Language)}\"><head><meta charset=\"utf-8\">");
        sb.AppendLine($"<title>{MarkdownSnippet.EscapeHtml(summary.Title)}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine(":root{color-scheme:light dark;--bg:#fbfaf7;--fg:#26231f;--muted:#7a746a;--border:#e5dfd4;}");
        sb.AppendLine("@media(prefers-color-scheme:dark){:root{--bg:#1c1b19;--fg:#e6e1d8;--muted:#9a948a;--border:#35332f;}}");
        sb.AppendLine("body{margin:0;padding:32px;background:var(--bg);color:var(--fg);font:16px/1.6 'Sitka Text',Georgia,serif;max-width:760px;margin:0 auto;}");
        sb.AppendLine("header{display:flex;gap:24px;align-items:flex-start;margin-bottom:28px;padding-bottom:20px;border-bottom:1px solid var(--border);}");
        sb.AppendLine("header img{width:110px;border-radius:4px;box-shadow:0 4px 12px rgba(0,0,0,.18);}");
        sb.AppendLine("h1{margin:0 0 6px;font-size:28px;font-weight:500;}");
        sb.AppendLine(".meta{color:var(--muted);font:13px/1.4 'Segoe UI Variable','Segoe UI',sans-serif;}");
        sb.AppendLine(".toc{list-style:none;padding:0;margin:0 0 28px;font:14px/1.6 'Segoe UI Variable','Segoe UI',sans-serif;}");
        sb.AppendLine(".toc li{display:flex;justify-content:space-between;padding:2px 0;}");
        sb.AppendLine(".toc .part{font-weight:600;text-transform:uppercase;font-size:11px;letter-spacing:.06em;color:var(--muted);margin-top:10px;}");
        sb.AppendLine(".break{text-align:center;color:var(--muted);letter-spacing:.2em;}");
        sb.AppendLine("</style></head><body><header>");
        if (!string.IsNullOrEmpty(coverSource))
            sb.AppendLine($"<img src=\"{MarkdownSnippet.EscapeHtml(coverSource)}\" alt=\"Titelbild\">");
        sb.AppendLine("<div>");
        sb.AppendLine($"<h1>{MarkdownSnippet.EscapeHtml(summary.Title)}</h1>");
        if (!string.IsNullOrEmpty(authors))
            sb.AppendLine($"<div class=\"meta\">{MarkdownSnippet.EscapeHtml(authors)}</div>");
        sb.AppendLine($"<div class=\"meta\">{summary.TotalWords.ToString("N0", de)} Wörter · {summary.Chapters.Count} Kapitel · {summary.SceneCount} Szenen</div>");
        sb.AppendLine("</div></header>");

        sb.AppendLine("<ul class=\"toc\">");
        string? lastPart = null;
        foreach (var ch in summary.Chapters)
        {
            if (ch.Part != lastPart && ch.Part is not null)
            {
                sb.AppendLine($"<li class=\"part\"><span>{MarkdownSnippet.EscapeHtml(ch.Part)}</span></li>");
                lastPart = ch.Part;
            }
            sb.AppendLine($"<li><span>{MarkdownSnippet.EscapeHtml(ch.Title)}</span><span class=\"meta\">{ch.Words.ToString("N0", de)}</span></li>");
        }
        sb.AppendLine("</ul>");

        if (!string.IsNullOrWhiteSpace(summary.Opening))
        {
            sb.AppendLine("<section>");
            sb.Append(MarkdownSnippet.ToHtml(summary.Opening, openingWords));
            sb.AppendLine("</section>");
        }

        sb.AppendLine("</body></html>");
        return sb.ToString();
    }
}
