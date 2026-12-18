using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Zadur.App.Services;
using Zadur.App.ViewModels;

namespace Zadur.App.Views;

public sealed partial class FindBarControl : UserControl
{
    private BookSession? _session;
    private bool _suppress;

    public FindBarControl()
    {
        InitializeComponent();
    }

    public void BindSession(BookSession? session)
    {
        _session = session;
        RefreshState();
    }

    public void FocusInput(bool replaceMode, string? seedQuery = null)
    {
        _suppress = true;
        if (!string.IsNullOrEmpty(seedQuery))
            FindBox.Text = seedQuery;
        ReplaceToggle.IsChecked = replaceMode;
        ReplaceRow.Visibility = replaceMode ? Visibility.Visible : Visibility.Collapsed;
        _suppress = false;

        FindBox.Focus(FocusState.Programmatic);
        FindBox.SelectAll();

        if (_session is not null && !string.IsNullOrEmpty(FindBox.Text))
            _ = _session.RunFindAsync(FindBox.Text, replaceMode);
        RefreshState();
    }

    public void RefreshState()
    {
        if (_session is null)
        {
            MatchCountText.Text = string.Empty;
            return;
        }

        ReplaceToggle.IsChecked = _session.IsReplaceMode;
        ReplaceRow.Visibility = _session.IsReplaceMode ? Visibility.Visible : Visibility.Collapsed;

        var total = _session.Search.Matches.Count;
        if (string.IsNullOrEmpty(FindBox.Text))
        {
            MatchCountText.Text = string.Empty;
        }
        else if (total == 0)
        {
            MatchCountText.Text = "Keine Treffer";
        }
        else
        {
            var cur = (_session.CurrentSearchMatchIndex ?? 0) + 1;
            var scenes = _session.Search.SceneCount;
            MatchCountText.Text = scenes > 1
                ? $"{cur} von {total} ({scenes} Szenen)"
                : $"{cur} von {total}";
        }

        ReplaceOneBtn.IsEnabled = total > 0;
        ReplaceAllBtn.IsEnabled = total > 0;
    }

    private async void OnFindTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppress || _session is null) return;
        await _session.RunFindAsync(FindBox.Text, ReplaceToggle.IsChecked == true);
        RefreshState();
    }

    private async void OnFindKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_session is null) return;
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await _session.StepFindAsync(forward: true);
            RefreshState();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            await _session.CloseFindAsync();
        }
    }

    private async void OnReplaceKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_session is null) return;
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await _session.ReplaceCurrentMatchAsync(ReplaceBox.Text);
            RefreshState();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            await _session.CloseFindAsync();
        }
    }

    private async void OnPrevClick(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        await _session.StepFindAsync(forward: false);
        RefreshState();
    }

    private async void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        await _session.StepFindAsync(forward: true);
        RefreshState();
    }

    private async void OnReplaceToggleClick(object sender, RoutedEventArgs e)
    {
        var replace = ReplaceToggle.IsChecked == true;
        ReplaceRow.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        if (_session is not null)
        {
            await _session.RunFindAsync(FindBox.Text, replace);
            RefreshState();
        }
    }

    private async void OnReplaceOneClick(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        await _session.ReplaceCurrentMatchAsync(ReplaceBox.Text);
        RefreshState();
    }

    private async void OnReplaceAllClick(object sender, RoutedEventArgs e)
    {
        if (_session is null || _session.Search.Matches.Count == 0) return;
        var count = _session.Search.Matches.Count;
        var scenes = _session.Search.SceneCount;
        var ok = await WindowHelper.ConfirmAsync(
            XamlRoot,
            "Alle Fundstellen ersetzen?",
            $"„{FindBox.Text}“ wird {count}-mal in {scenes} {(scenes == 1 ? "Szene" : "Szenen")} durch „{ReplaceBox.Text}“ ersetzt. Vorher legt Zadur einen Schnappschuss an.",
            "Alle ersetzen");
        if (!ok) return;
        await _session.ReplaceAllMatchesAsync(ReplaceBox.Text);
        RefreshState();
    }

    private async void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_session is not null)
            await _session.CloseFindAsync();
    }
}
