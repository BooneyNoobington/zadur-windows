using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace Zadur.Core.Platform;

/// <summary>
/// Native Windows Explorer integration for `.crea` and `.stet` book folders:
/// - Writes a hidden `desktop.ini` (ignored by git via .git/info/exclude) so Windows Explorer displays
///   Zadur's icon and "Zadur-Buch" tooltip on every book folder.
/// - Registers a per-user Explorer context menu ("Mit Zadur öffnen") without requiring admin privileges.
/// - Opens folders / highlights files in Windows Explorer cleanly.
/// </summary>
public static class WindowsShell
{
    public static void MarkBookFolder(string bookDir, string? iconResourcePath = null)
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(bookDir))
            return;

        try
        {
            // Ensure desktop.ini is excluded locally in git without polluting the book's shared .gitignore
            var gitInfoDir = Path.Combine(bookDir, ".git", "info");
            if (Directory.Exists(gitInfoDir))
            {
                var excludePath = Path.Combine(gitInfoDir, "exclude");
                var existing = File.Exists(excludePath) ? File.ReadAllText(excludePath, Encoding.UTF8) : string.Empty;
                if (!existing.Contains("desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    var prefix = existing.Length == 0 || existing.EndsWith('\n') ? existing : existing + "\n";
                    File.WriteAllText(excludePath, prefix + "desktop.ini\n", new UTF8Encoding(false));
                }
            }

            var iconPath = iconResourcePath ?? Path.Combine(AppContext.BaseDirectory, "Assets", "Zadur.ico");
            if (!File.Exists(iconPath))
                return;

            var desktopIni = Path.Combine(bookDir, "desktop.ini");
            var content = $"[.ShellClassInfo]\r\nIconResource={iconPath},0\r\nInfoTip=Zadur-Buch\r\n";

            if (File.Exists(desktopIni))
            {
                var existingContent = File.ReadAllText(desktopIni, Encoding.Unicode);
                if (existingContent == content) return;
                File.SetAttributes(desktopIni, FileAttributes.Normal);
            }

            File.WriteAllText(desktopIni, content, Encoding.Unicode);
            File.SetAttributes(desktopIni, FileAttributes.Hidden | FileAttributes.System);

            var dirAttrs = File.GetAttributes(bookDir);
            if (!dirAttrs.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(bookDir, dirAttrs | FileAttributes.ReadOnly);
        }
        catch
        {
            // Best-effort Explorer visual enhancement
        }
    }

    public static void RevealInExplorer(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var full = Path.GetFullPath(path);
            if (File.Exists(full) || Directory.Exists(full))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{full}\"",
                    UseShellExecute = true
                });
            }
        }
        catch { /* ignore */ }
    }

    public static void OpenWithDefaultApp(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.GetFullPath(path),
                UseShellExecute = true
            });
        }
        catch { /* ignore */ }
    }

    public static bool RegisterPerUserShellIntegration(string exePath, string iconPath)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var shellKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Directory\shell\ZadurOpen");
            shellKey.SetValue(null, "Mit Zadur öffnen");
            if (File.Exists(iconPath))
                shellKey.SetValue("Icon", iconPath);
            // Show context menu specifically on folders ending in .crea or .stet
            shellKey.SetValue("AppliesTo", "System.FileName:\"*.crea\" OR System.FileName:\"*.stet\"");

            using var cmdKey = shellKey.CreateSubKey("command");
            cmdKey.SetValue(null, $"\"{exePath}\" \"%1\"");
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool UnregisterPerUserShellIntegration()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\Directory\shell\ZadurOpen", throwOnMissingSubKey: false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
