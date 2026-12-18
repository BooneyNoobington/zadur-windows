using System.Globalization;
using System.Text;
using Zadur.Core.Git;
using Zadur.Core.Platform;

namespace Zadur.Core.Books;

public sealed class ExportException(string message, IReadOnlyList<string>? missingTools = null) : Exception(message)
{
    public IReadOnlyList<string> MissingTools { get; } = missingTools ?? [];
}

public sealed record ExportResult(string FilePath, ExportStamp Stamp, string Tag);

public static class Exporter
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static string? FindTool(string name)
    {
        if (ExportTools.Installed(name) is { } own)
            return own;
        return Tools.FindExecutable(name);
    }

    public static List<string> MissingTools(ExportFormat format)
    {
        var missing = new List<string>();
        if (format.NeedsPandoc() && FindTool("pandoc") is null) missing.Add("pandoc");
        if (format.NeedsTypst() && FindTool("typst") is null) missing.Add("typst");
        return missing;
    }

    public static string ResourcePath(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Resources", name);
        if (!File.Exists(path))
            throw new ExportException($"Die Vorlage „{name}“ fehlt in Zadur.");
        return path;
    }

    public static async Task<ExportResult> ExportAsync(Book book, ExportOptions options, string destinationFile)
    {
        var missing = MissingTools(options.Format);
        if (missing.Count > 0)
        {
            throw new ExportException(
                $"Für diesen Export fehlt {string.Join(" und ", missing)}. Zadur kann die Werkzeuge direkt laden, oder du installierst sie über winget.",
                missing);
        }

        await book.SaveVersionAsync();
        var stamp = new ExportStamp(
            await book.Git.HeadCommitAsync() ?? string.Empty,
            DateTimeOffset.Now,
            await book.DisplayNameAsync(await book.CurrentBranchAsync()),
            book.TotalWords());

        var work = Path.Combine(Path.GetTempPath(), $"zadur-export-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);

        try
        {
            var hasParts = book.Manifest.Structure.Any(n => n.IsPart);
            var extra = new Dictionary<string, string>(StringComparer.Ordinal);
            if (hasParts) extra["zadur-has-parts"] = "true";

            var coverPath = book.CoverPath;
            if (coverPath is not null && options.Format == ExportFormat.PdfBook)
            {
                var coverName = "cover" + Path.GetExtension(coverPath).ToLowerInvariant();
                File.Copy(coverPath, Path.Combine(work, coverName), overwrite: true);
                extra["zadur-cover"] = coverName;
            }

            var md = CombinedMarkdown.Build(book, options, stamp, extra);
            var sourcePath = Path.Combine(work, "buch.md");
            await File.WriteAllTextAsync(sourcePath, md, Utf8NoBom);
            var outputPath = Path.Combine(work, "ausgabe." + options.Format.FileExtension());
            File.Copy(ResourcePath("zadur.lua"), Path.Combine(work, "zadur.lua"), overwrite: true);

            var basePandoc = new List<string> { "--from=markdown-smart", "--wrap=none", "--lua-filter=zadur.lua", "buch.md" };

            switch (options.Format)
            {
                case ExportFormat.Markdown:
                    File.Copy(sourcePath, outputPath, overwrite: true);
                    break;

                case ExportFormat.PdfManuscript:
                case ExportFormat.PdfBook:
                {
                    var tpl = options.Format == ExportFormat.PdfBook ? "book.typ" : "manuscript.typ";
                    File.Copy(ResourcePath(tpl), Path.Combine(work, "vorlage.typ"), overwrite: true);
                    var args = new List<string>(basePandoc) { "--to=typst", "--template=vorlage.typ", "--output=buch.typ" };
                    await RunToolAsync("pandoc", args, work);
                    await RunToolAsync("typst", ["compile", "--root", work, "buch.typ", Path.GetFileName(outputPath)], work);
                    break;
                }

                case ExportFormat.Epub:
                {
                    var css = new StringBuilder();
                    if (!string.IsNullOrWhiteSpace(book.Manifest.EpubCss))
                    {
                        var ownCss = Path.Combine(book.DirectoryPath, book.Manifest.EpubCss.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(ownCss))
                            css.Append(await File.ReadAllTextAsync(ownCss, Encoding.UTF8)).Append('\n');
                    }
                    css.Append(await File.ReadAllTextAsync(ResourcePath("epub.css"), Encoding.UTF8));
                    await File.WriteAllTextAsync(Path.Combine(work, "stil.css"), css.ToString(), Utf8NoBom);

                    var depth = hasParts ? "2" : "1";
                    var args = new List<string>(basePandoc)
                    {
                        "--to=epub3", "--toc", $"--toc-depth={depth}", $"--split-level={depth}",
                        "--css=stil.css", $"--output={Path.GetFileName(outputPath)}"
                    };
                    if (coverPath is not null)
                        args.Add($"--epub-cover-image={coverPath}");
                    await RunToolAsync("pandoc", args, work);
                    break;
                }

                case ExportFormat.Docx:
                {
                    File.Copy(ResourcePath("reference.docx"), Path.Combine(work, "vorlage.docx"), overwrite: true);
                    var args = new List<string>(basePandoc) { "--to=docx", "--reference-doc=vorlage.docx", $"--output={Path.GetFileName(outputPath)}" };
                    await RunToolAsync("pandoc", args, work);
                    break;
                }

                case ExportFormat.Odt:
                {
                    var args = new List<string>(basePandoc) { "--to=odt", $"--output={Path.GetFileName(outputPath)}" };
                    await RunToolAsync("pandoc", args, work);
                    break;
                }
            }

            var destDir = Path.GetDirectoryName(destinationFile);
            if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
            File.Move(outputPath, destinationFile, overwrite: true);

            var tag = await TagExportAsync(book, options.Format, Path.GetFileName(destinationFile));
            return new ExportResult(destinationFile, stamp, tag);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch { /* ignore */ }
        }
    }

    private static async Task RunToolAsync(string name, IReadOnlyList<string> args, string workDir)
    {
        var exe = FindTool(name) ?? throw new ExportException($"Werkzeug fehlt: {name}", [name]);
        var ownDirs = new[] { "pandoc", "typst" }
            .Select(ExportTools.Installed)
            .Where(p => p is not null)
            .Select(p => Path.GetDirectoryName(p!)!)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var envPath = string.Join(Path.PathSeparator, ownDirs.Append(Environment.GetEnvironmentVariable("PATH") ?? string.Empty));
        var res = await Tools.RunAsync(exe, args, environment: new Dictionary<string, string?> { ["PATH"] = envPath }, workingDirectory: workDir);
        if (res.ExitCode != 0)
        {
            var tail = res.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(6);
            throw new ExportException($"{name} ist beim Export gescheitert: {string.Join("\n", tail)}");
        }
    }

    private static async Task<string> TagExportAsync(Book book, ExportFormat format, string fileName)
    {
        var date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var slug = $"{date}-{format.TagName()}";
        var unique = await book.Versions.UniqueNameAsync(slug, ["tags/" + BookVersions.ExportTagPrefix]);
        var tag = BookVersions.ExportTagPrefix + unique;
        var msg = $"Export: {format.Label()}\n\nDatei: {fileName}\n";
        await book.Git.CreateTagAsync(tag, "HEAD", msg, book.Manifest.Authors.FirstOrDefault() ?? "Zadur");
        return tag;
    }
}
