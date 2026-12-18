using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Zadur.App.Services;

public static class WindowHelper
{
    public static IntPtr GetHwnd(Window window) => WindowNative.GetWindowHandle(window);

    public static void ConfigureWindow(Window window, string title, int width, int height, bool extendTitleBar = false)
    {
        window.Title = title;
        try
        {
            window.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
        catch
        {
            try { window.SystemBackdrop = new MicaBackdrop(); } catch { }
        }

        if (extendTitleBar)
            window.ExtendsContentIntoTitleBar = true;

        var hwnd = GetHwnd(window);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (extendTitleBar)
        {
            try
            {
                appWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
                appWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            }
            catch { /* ignore on older Windows */ }
        }

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Zadur.ico");
        if (File.Exists(iconPath))
            appWindow.SetIcon(iconPath);

        var scale = GetDpiScaleForWindow(hwnd);
        appWindow.Resize(new SizeInt32((int)Math.Round(width * scale), (int)Math.Round(height * scale)));
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private static double GetDpiScaleForWindow(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch
        {
            return 1.0;
        }
    }

    public static void ApplyTheme(Window window, ElementTheme theme)
    {
        if (window.Content is FrameworkElement fe)
            fe.RequestedTheme = theme;
    }

    public static void OpenInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    public static void OpenWithDefaultApp(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Where(c => Array.IndexOf(invalid, c) < 0).ToArray()).Trim('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) ? "Buch" : cleaned;
    }

    public static bool IsSupportedCoverFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp";

    public static async Task<string?> PickFolderAsync(Window owner, string? commitButton = null)
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        picker.FileTypeFilter.Add("*");
        if (!string.IsNullOrEmpty(commitButton))
            picker.CommitButtonText = commitButton;
        InitializeWithWindow.Initialize(picker, GetHwnd(owner));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    public static async Task<string?> PickOpenFileAsync(Window owner, IEnumerable<string> extensions, string? commitButton = null)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        foreach (var ext in extensions)
            picker.FileTypeFilter.Add(ext);
        if (!string.IsNullOrEmpty(commitButton))
            picker.CommitButtonText = commitButton;
        InitializeWithWindow.Initialize(picker, GetHwnd(owner));
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public static async Task<string?> PickSaveFileAsync(
        Window owner,
        string suggestedName,
        string choiceLabel,
        IList<string> extensions)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedName
        };
        picker.FileTypeChoices.Add(choiceLabel, extensions);
        InitializeWithWindow.Initialize(picker, GetHwnd(owner));
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    public static async Task<ContentDialogResult> ShowDialogAsync(XamlRoot xamlRoot, ContentDialog dialog)
    {
        dialog.XamlRoot = xamlRoot;
        if (App.MainWindowInstance?.Content is FrameworkElement fe)
            dialog.RequestedTheme = fe.RequestedTheme;
        return await dialog.ShowAsync();
    }

    public static async Task ShowMessageAsync(XamlRoot xamlRoot, string title, string message)
    {
        var dlg = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 },
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close
        };
        await ShowDialogAsync(xamlRoot, dlg);
    }

    public static async Task<bool> ConfirmAsync(
        XamlRoot xamlRoot,
        string title,
        string message,
        string primaryText,
        string secondaryText = "Abbrechen")
    {
        var dlg = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 },
            PrimaryButtonText = primaryText,
            CloseButtonText = secondaryText,
            DefaultButton = ContentDialogButton.Primary
        };
        return await ShowDialogAsync(xamlRoot, dlg) == ContentDialogResult.Primary;
    }

    public static async Task<string?> PromptTextAsync(
        XamlRoot xamlRoot,
        string title,
        string label,
        string initialValue = "",
        string placeholder = "",
        string primaryText = "Speichern")
    {
        var box = new TextBox
        {
            Text = initialValue,
            PlaceholderText = placeholder,
            MinWidth = 340
        };
        box.SelectAll();

        var panel = new StackPanel { Spacing = 8 };
        if (!string.IsNullOrEmpty(label))
            panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);

        var dlg = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = primaryText,
            CloseButtonText = "Abbrechen",
            DefaultButton = ContentDialogButton.Primary
        };
        return await ShowDialogAsync(xamlRoot, dlg) == ContentDialogResult.Primary
            ? box.Text
            : null;
    }
}
