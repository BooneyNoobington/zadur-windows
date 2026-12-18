using System.Runtime.InteropServices;
using System.Text;
using Zadur.Core.Books;
using Zadur.Core.Platform;

namespace Zadur.App.Services;

public sealed class DiagnosticsLog
{
    private readonly object _lock = new();
    private readonly List<(DateTimeOffset Time, string Message)> _entries = [];

    public void Record(string message)
    {
        var anonymized = Anonymize(message);
        lock (_lock)
        {
            _entries.Add((DateTimeOffset.Now, anonymized));
            if (_entries.Count > 30)
                _entries.RemoveRange(0, _entries.Count - 30);
        }
    }

    public static string Anonymize(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home))
            text = text.Replace(home, "~", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    public string BuildTechnicalSummary(AppSettings settings, Book? openBook, string? currentBranch)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Zadur für Windows: 1.2.0");
        sb.AppendLine($"Windows: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($".NET: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"Git: {(Tools.IsUsingBundledGit ? "integriert (MinGit)" : Tools.GitExecutable is not null ? "System-Git" : "fehlt")}");
        sb.AppendLine($"Pandoc: {(Exporter.FindTool("pandoc") is not null ? "vorhanden" : "nicht installiert")}");
        sb.AppendLine($"Typst: {(Exporter.FindTool("typst") is not null ? "vorhanden" : "nicht installiert")}");
        sb.AppendLine($"Signatur: {(settings.SigningSetup is not null ? settings.SigningSetup.Method.Kind.ToString() : "aus")}");
        sb.AppendLine($"Zeitstempel: {(settings.TimestampsEnabled ? $"{settings.TimestampAuthorities.Count} Dienst(e)" : "aus")}");

        if (openBook is not null)
        {
            sb.AppendLine($"Offenes Buch (nur Zahlen): {openBook.Manifest.Chapters.Count} Kapitel, " +
                          $"{openBook.Manifest.SceneIds.Count} Szenen, {openBook.Manifest.PageSceneIds.Count} Buchseiten, " +
                          $"{openBook.TotalWords()} Wörter, Fassung={(currentBranch == "main" ? "Hauptfassung" : "Experiment")}");
        }
        else
        {
            sb.AppendLine("Offenes Buch: keines");
        }

        lock (_lock)
        {
            if (_entries.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Letzte Meldungen:");
                foreach (var (time, msg) in _entries.TakeLast(15))
                    sb.AppendLine($"  [{time:HH:mm:ss}] {msg}");
            }
        }

        return sb.ToString();
    }
}
