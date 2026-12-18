using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Zadur.Core.Platform;
using Zadur.Core.Zip;

namespace Zadur.Core.Books;

public sealed record ToolPackage(
    string Tool,
    string Version,
    string Url,
    string Sha256,
    long Size,
    string BinaryInsideArchive,
    IReadOnlyList<string> Extras);

public sealed class ToolInstallException(string message) : Exception(message);

public static class ExportTools
{
    public static string ToolsFolder
    {
        get => AppPaths.ToolsFolder;
        set => AppPaths.ToolsFolder = value;
    }

    public static string Architecture =>
        RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";

    public static Dictionary<string, Dictionary<string, ToolPackage>> Catalog { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pandoc"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["x64"] = new ToolPackage(
                Tool: "pandoc",
                Version: "3.14",
                Url: "https://github.com/jgm/pandoc/releases/download/3.14/pandoc-3.14-windows-x86_64.zip",
                Sha256: "0144b96e8c7b023fd382ec5ef5bdc475e873f1019d6fa72502492df2c9a94a3b",
                Size: 37_500_000,
                BinaryInsideArchive: "pandoc-3.14/pandoc.exe",
                Extras: ["pandoc-3.14/COPYRIGHT.txt", "pandoc-3.14/COPYING.rtf"]),
            ["arm64"] = new ToolPackage(
                Tool: "pandoc",
                Version: "3.14",
                Url: "https://github.com/jgm/pandoc/releases/download/3.14/pandoc-3.14-windows-x86_64.zip",
                Sha256: "0144b96e8c7b023fd382ec5ef5bdc475e873f1019d6fa72502492df2c9a94a3b",
                Size: 37_500_000,
                BinaryInsideArchive: "pandoc-3.14/pandoc.exe",
                Extras: ["pandoc-3.14/COPYRIGHT.txt", "pandoc-3.14/COPYING.rtf"]),
        },
        ["typst"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["x64"] = new ToolPackage(
                Tool: "typst",
                Version: "0.15.1",
                Url: "https://github.com/typst/typst/releases/download/v0.15.1/typst-x86_64-pc-windows-msvc.zip",
                Sha256: "19ce3551153c2fe7ee9fa2f95208310c8f4d3209fedb699e0333faf8913f6736",
                Size: 16_000_000,
                BinaryInsideArchive: "typst-x86_64-pc-windows-msvc/typst.exe",
                Extras: ["typst-x86_64-pc-windows-msvc/LICENSE", "typst-x86_64-pc-windows-msvc/NOTICE"]),
            ["arm64"] = new ToolPackage(
                Tool: "typst",
                Version: "0.15.1",
                Url: "https://github.com/typst/typst/releases/download/v0.15.1/typst-x86_64-pc-windows-msvc.zip",
                Sha256: "19ce3551153c2fe7ee9fa2f95208310c8f4d3209fedb699e0333faf8913f6736",
                Size: 16_000_000,
                BinaryInsideArchive: "typst-x86_64-pc-windows-msvc/typst.exe",
                Extras: ["typst-x86_64-pc-windows-msvc/LICENSE", "typst-x86_64-pc-windows-msvc/NOTICE"]),
        }
    };

    public static ToolPackage? PackageFor(string tool) =>
        Catalog.TryGetValue(tool, out var archs) && archs.TryGetValue(Architecture, out var pkg) ? pkg : null;

    public static string? Installed(string tool)
    {
        var pkg = PackageFor(tool);
        if (pkg is null) return null;
        var exe = Path.Combine(ToolsFolder, $"{pkg.Tool}-{pkg.Version}", pkg.Tool + ".exe");
        return File.Exists(exe) ? exe : null;
    }

    public static long DownloadSize(IEnumerable<string> tools) =>
        tools.Select(PackageFor).Where(p => p is not null).Sum(p => p!.Size);

    public delegate Task<string> DownloadFunc(string url, Action<double> progress, CancellationToken ct);

    public static async Task InstallAsync(
        IEnumerable<string> tools,
        Action<double>? progress = null,
        DownloadFunc? downloader = null,
        CancellationToken ct = default)
    {
        var packages = new List<ToolPackage>();
        foreach (var t in tools)
        {
            if (Installed(t) is not null) continue;
            var pkg = PackageFor(t) ?? throw new ToolInstallException($"Für {t} gibt es kein Windows-Paket im Katalog.");
            packages.Add(pkg);
        }

        if (packages.Count == 0)
        {
            progress?.Invoke(1.0);
            return;
        }

        downloader ??= HttpDownloadAsync;
        double total = Math.Max(1, packages.Sum(p => p.Size));
        double done = 0;

        foreach (var pkg in packages)
        {
            var baseDone = done;
            string archive;
            try
            {
                archive = await downloader(pkg.Url, frac => progress?.Invoke((baseDone + frac * pkg.Size) / total), ct);
            }
            catch (Exception ex) when (ex is not ToolInstallException)
            {
                throw new ToolInstallException($"{pkg.Tool} konnte nicht geladen werden: {ex.Message}");
            }

            try
            {
                await PlaceAsync(pkg, archive, ct);
            }
            finally
            {
                try { if (File.Exists(archive)) File.Delete(archive); } catch { /* ignore */ }
            }

            done += pkg.Size;
            progress?.Invoke(done / total);
        }
    }

    internal static async Task PlaceAsync(ToolPackage pkg, string archivePath, CancellationToken ct = default)
    {
        var actualHash = await ComputeSha256Async(archivePath, ct);
        if (!string.Equals(actualHash, pkg.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new ToolInstallException($"Die geladene Datei von {pkg.Tool} stimmt nicht mit der erwarteten Prüfsumme überein und wurde verworfen.");

        var unpackDir = Path.Combine(Path.GetTempPath(), $"zadur-tool-{Guid.NewGuid():N}");
        Directory.CreateDirectory(unpackDir);
        try
        {
            BackupUtil.ExtractSafe(archivePath, unpackDir);
            var binaryPath = Path.Combine(unpackDir, pkg.BinaryInsideArchive.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(binaryPath))
                throw new ToolInstallException($"{pkg.Tool} ließ sich nicht auspacken (Programmdatei fehlt).");

            Directory.CreateDirectory(ToolsFolder);
            var targetDir = Path.Combine(ToolsFolder, $"{pkg.Tool}-{pkg.Version}");
            var stagingDir = Path.Combine(ToolsFolder, $".{pkg.Tool}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);

            var stagedBinary = Path.Combine(stagingDir, pkg.Tool + ".exe");
            File.Move(binaryPath, stagedBinary, overwrite: true);
            foreach (var extra in pkg.Extras)
            {
                var srcExtra = Path.Combine(unpackDir, extra.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(srcExtra))
                    File.Move(srcExtra, Path.Combine(stagingDir, Path.GetFileName(extra)), overwrite: true);
            }

            // Clear Mark-of-the-Web ADS if present on Windows
            try
            {
                var zone = stagedBinary + ":Zone.Identifier";
                if (File.Exists(zone)) File.Delete(zone);
            }
            catch { /* ignore */ }

            var check = await Tools.RunAsync(stagedBinary, ["--version"], ct: ct);
            if (check.ExitCode != 0 || !check.Text.Contains(pkg.Version, StringComparison.Ordinal))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { /* ignore */ }
                throw new ToolInstallException($"{pkg.Tool} wurde geladen, startet aber nicht wie erwartet.");
            }

            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
            Directory.Move(stagingDir, targetDir);
        }
        finally
        {
            try { Directory.Delete(unpackDir, recursive: true); } catch { /* ignore */ }
        }
    }

    public static void UninstallAll()
    {
        if (Directory.Exists(ToolsFolder))
            Directory.Delete(ToolsFolder, recursive: true);
    }

    public static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<string> HttpDownloadAsync(string url, Action<double> progress, CancellationToken ct)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Zadur-Windows/1.2");
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? -1L;
        var dest = Path.Combine(Path.GetTempPath(), $"zadur-dl-{Guid.NewGuid():N}.zip");

        await using var src = await response.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(dest);
        var buf = new byte[65536];
        long downloaded = 0;
        int read;
        while ((read = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, read), ct);
            downloaded += read;
            if (total > 0) progress(Math.Min(1.0, (double)downloaded / total));
        }
        return dest;
    }
}
