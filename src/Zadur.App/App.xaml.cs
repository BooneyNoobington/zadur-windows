using Microsoft.UI.Xaml;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.App.Views;

namespace Zadur.App;

public partial class App : Application
{
    public static MainWindow? MainWindowInstance { get; private set; }
    public static WindowManager Windows { get; } = new();

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var main = new MainWindow();
        MainWindowInstance = main;
        ApplyThemeToAllWindows(AppViewModel.Shared.Settings.Theme);
        AppViewModel.Shared.ThemeChanged += ApplyThemeToAllWindows;
        main.Activate();

        if (!string.IsNullOrEmpty(Program.InitialBookPath))
        {
            var initial = Program.InitialBookPath;
            main.DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(150);
                await AppViewModel.Shared.OpenBookAsync(initial);
            });
        }
        else if (!AppViewModel.Shared.Settings.WelcomeShown && AppViewModel.Shared.ShelfCards.Count == 0)
        {
            main.DispatcherQueue.TryEnqueue(async () =>
            {
                await Task.Delay(350);
                await main.ShowWelcomeTourIfNeededAsync();
            });
        }
    }

    public static void ApplyThemeToAllWindows(string theme)
    {
        var requested = theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        if (MainWindowInstance?.Content is FrameworkElement root)
            root.RequestedTheme = requested;

        Windows.ApplyTheme(requested);

        if (AppViewModel.Shared.Session?.Editor is { IsReady: true } editor)
            _ = editor.SetThemeAsync(theme);
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Console.Error.WriteLine($"ZADUR UNHANDLED: {e.Exception}");
        AppViewModel.Shared.Diagnostics.Record($"Unbehandelter Fehler: {e.Exception}");
        e.Handled = true;
        AppViewModel.Shared.RaiseError($"Ein unerwarteter Fehler ist aufgetreten: {e.Message}");
    }
}
