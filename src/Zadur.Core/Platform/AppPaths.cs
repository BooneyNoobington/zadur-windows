namespace Zadur.Core.Platform;

public static class AppPaths
{
    public static string AppDataFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zadur");

    public static string KeysFolder { get; set; } = Path.Combine(AppDataFolder, "Keys");
    public static string ToolsFolder { get; set; } = Path.Combine(AppDataFolder, "Tools");
    public static string EmptyHooksFolder => Path.Combine(AppDataFolder, "NoHooks");
    public static string SettingsFile => Path.Combine(AppDataFolder, "settings.json");

    public static string DefaultBooksFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Bücher");

    public static string DefaultBackupsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Zadur-Backups");

    public static string EnsureEmptyHooksFolder()
    {
        Directory.CreateDirectory(EmptyHooksFolder);
        return EmptyHooksFolder;
    }
}
