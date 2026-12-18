using Microsoft.UI.Xaml;

namespace Zadur.App.Services;

/// <summary>
/// Tracks singleton secondary windows (Wiki, History Graph, Timeline, Stats, Spelling, Help, Settings, Conflicts)
/// so clicking a menu item focuses an existing window instead of spawning duplicates, and closes book-scoped
/// windows cleanly when a book is closed.
/// </summary>
public sealed class WindowManager
{
    private readonly Dictionary<string, (Window Window, bool BookScoped)> _windows = new(StringComparer.Ordinal);

    public T ShowOrActivate<T>(string key, bool bookScoped, Func<T> factory) where T : Window
    {
        if (_windows.TryGetValue(key, out var existing) && existing.Window is T typed)
        {
            typed.Activate();
            return typed;
        }

        var win = factory();
        if (App.MainWindowInstance?.Content is FrameworkElement fe)
            WindowHelper.ApplyTheme(win, fe.RequestedTheme);

        win.Closed += (_, _) => _windows.Remove(key);
        _windows[key] = (win, bookScoped);
        win.Activate();
        return win;
    }

    public void ApplyTheme(ElementTheme theme)
    {
        foreach (var (win, _) in _windows.Values)
            WindowHelper.ApplyTheme(win, theme);
    }

    public void CloseBookWindows()
    {
        foreach (var key in _windows.Where(kv => kv.Value.BookScoped).Select(kv => kv.Key).ToList())
        {
            if (_windows.TryGetValue(key, out var entry))
            {
                _windows.Remove(key);
                try { entry.Window.Close(); } catch { /* ignore */ }
            }
        }
    }

    public void CloseAll()
    {
        foreach (var key in _windows.Keys.ToList())
        {
            if (_windows.TryGetValue(key, out var entry))
            {
                _windows.Remove(key);
                try { entry.Window.Close(); } catch { /* ignore */ }
            }
        }
    }
}
