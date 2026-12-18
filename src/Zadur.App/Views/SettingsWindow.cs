using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Crypto;
using Zadur.Core.Platform;

namespace Zadur.App.Views;

public sealed class SettingsWindow : Window
{
    private readonly Func<Task> _onEditorSettingsChanged;
    private readonly AppSettings _settings = AppViewModel.Shared.Settings;
    private readonly StackPanel _signingPanel = new() { Spacing = 10 };
    private readonly StackPanel _tsaPanel = new() { Spacing = 8 };

    public SettingsWindow(Func<Task> onEditorSettingsChanged)
    {
        _onEditorSettingsChanged = onEditorSettingsChanged;
        WindowHelper.ConfigureWindow(this, "Einstellungen – Zadur", 760, 620);

        var pivot = new Pivot { Padding = new Thickness(16, 8, 16, 16) };
        pivot.Items.Add(new PivotItem { Header = "Darstellung & Editor", Content = new ScrollViewer { Content = BuildEditorTab() } });
        pivot.Items.Add(new PivotItem { Header = "Signatur & Zeitstempel", Content = new ScrollViewer { Content = BuildSigningTab() } });
        pivot.Items.Add(new PivotItem { Header = "Bücher & Windows", Content = new ScrollViewer { Content = BuildWindowsTab() } });

        Content = pivot;
        _ = RefreshSigningAsync();
    }

    private UIElement BuildEditorTab()
    {
        var panel = new StackPanel { Padding = new Thickness(8, 12, 8, 24), Spacing = 14, MaxWidth = 540, HorizontalAlignment = HorizontalAlignment.Left };

        // Theme
        var themeCombo = new ComboBox { Header = "Erscheinungsbild", HorizontalAlignment = HorizontalAlignment.Stretch };
        var themes = new[] { ("system", "Windows-Einstellung übernehmen"), ("light", "Hell"), ("dark", "Dunkel") };
        foreach (var (_, lbl) in themes) themeCombo.Items.Add(lbl);
        themeCombo.SelectedIndex = Math.Max(0, Array.FindIndex(themes, t => t.Item1 == _settings.Theme));
        themeCombo.SelectionChanged += (_, _) =>
        {
            if (themeCombo.SelectedIndex < 0) return;
            AppViewModel.Shared.SetTheme(themes[themeCombo.SelectedIndex].Item1);
        };
        panel.Children.Add(themeCombo);

        // Font family
        var fontCombo = new ComboBox { Header = "Schriftart im Editor", HorizontalAlignment = HorizontalAlignment.Stretch };
        var fonts = new[] { ("serif", "Serif (Sitka Text / Georgia)"), ("sans", "Serifenlos (Segoe UI Variable)"), ("mono", "Schreibmaschine (Cascadia Mono)") };
        foreach (var (_, lbl) in fonts) fontCombo.Items.Add(lbl);
        fontCombo.SelectedIndex = Math.Max(0, Array.FindIndex(fonts, f => f.Item1 == _settings.EditorFont));
        fontCombo.SelectionChanged += async (_, _) =>
        {
            if (fontCombo.SelectedIndex < 0) return;
            _settings.EditorFont = fonts[fontCombo.SelectedIndex].Item1;
            _settings.Save();
            await _onEditorSettingsChanged();
        };
        panel.Children.Add(fontCombo);

        // Font size
        var sizeSlider = new Slider { Header = $"Schriftgröße ({_settings.EditorFontSize} px)", Minimum = 13, Maximum = 30, Value = _settings.EditorFontSize };
        sizeSlider.ValueChanged += async (_, _) =>
        {
            _settings.EditorFontSize = (int)sizeSlider.Value;
            sizeSlider.Header = $"Schriftgröße ({_settings.EditorFontSize} px)";
            _settings.Save();
            await _onEditorSettingsChanged();
        };
        panel.Children.Add(sizeSlider);

        // Line height
        var lhSlider = new Slider { Header = $"Zeilenabstand ({_settings.EditorLineHeight:F2})", Minimum = 1.2, Maximum = 2.2, StepFrequency = 0.05, Value = _settings.EditorLineHeight };
        lhSlider.ValueChanged += async (_, _) =>
        {
            _settings.EditorLineHeight = Math.Round(lhSlider.Value, 2);
            lhSlider.Header = $"Zeilenabstand ({_settings.EditorLineHeight:F2})";
            _settings.Save();
            await _onEditorSettingsChanged();
        };
        panel.Children.Add(lhSlider);

        // Column width
        var colSlider = new Slider { Header = $"Spaltenbreite ({_settings.EditorColumnWidth} em)", Minimum = 26, Maximum = 56, Value = _settings.EditorColumnWidth };
        colSlider.ValueChanged += async (_, _) =>
        {
            _settings.EditorColumnWidth = (int)colSlider.Value;
            colSlider.Header = $"Spaltenbreite ({_settings.EditorColumnWidth} em)";
            _settings.Save();
            await _onEditorSettingsChanged();
        };
        panel.Children.Add(colSlider);

        // Toggles
        var spellToggle = new ToggleSwitch { Header = "Rechtschreibprüfung beim Tippen", IsOn = _settings.CheckSpelling };
        spellToggle.Toggled += (_, _) =>
        {
            _settings.CheckSpelling = spellToggle.IsOn;
            _settings.Save();
            AppViewModel.Shared.Session?.ScheduleSpellCheck(0);
        };
        panel.Children.Add(spellToggle);

        var wikiToggle = new ToggleSwitch { Header = "Wiki-Namen im Text dezent unterstreichen", IsOn = _settings.ShowWikiTerms };
        wikiToggle.Toggled += async (_, _) =>
        {
            _settings.ShowWikiTerms = wikiToggle.IsOn;
            _settings.Save();
            await _onEditorSettingsChanged();
        };
        panel.Children.Add(wikiToggle);

        // Daily goal
        var goalBox = new NumberBox { Header = "Tagesziel (Wörter, 0 = aus)", Minimum = 0, Value = _settings.DailyWordGoal, Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
        goalBox.LostFocus += (_, _) =>
        {
            _settings.DailyWordGoal = double.IsNaN(goalBox.Value) ? 0 : Math.Max(0, (int)goalBox.Value);
            _settings.Save();
        };
        panel.Children.Add(goalBox);

        return panel;
    }

    private UIElement BuildSigningTab()
    {
        var panel = new StackPanel { Padding = new Thickness(8, 12, 8, 24), Spacing = 16, MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Left };

        panel.Children.Add(new TextBlock { Text = "Versionen signieren (Urheberschaft)", FontSize = 15, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "Jede gesicherte Version kann kryptografisch signiert werden – mit einem eigenen Zadur-Schlüssel (Ed25519), dem Windows OpenSSH-Agent, einem S/MIME-Zertifikat oder Gpg4win.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78
        });
        panel.Children.Add(_signingPanel);

        panel.Children.Add(new TextBlock { Text = "Zeitstempel (RFC 3161)", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        var tsToggle = new ToggleSwitch { Header = "Tägliche Zeitstempel automatisch holen", IsOn = _settings.TimestampsEnabled };
        tsToggle.Toggled += (_, _) =>
        {
            _settings.TimestampsEnabled = tsToggle.IsOn;
            _settings.Save();
        };
        panel.Children.Add(tsToggle);
        panel.Children.Add(_tsaPanel);
        RebuildTsaPanel();

        return panel;
    }

    private async Task RefreshSigningAsync()
    {
        _signingPanel.Children.Clear();
        var current = _settings.SigningSetup;

        if (current is not null)
        {
            var card = new Border
            {
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(6),
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = $"Aktiv: {current.Label}", FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = current.Fingerprint, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), FontSize = 11.5, Opacity = 0.78 }
                    }
                }
            };
            _signingPanel.Children.Add(card);

            var disableBtn = new Button { Content = "Signieren ausschalten" };
            disableBtn.Click += async (_, _) =>
            {
                _settings.SigningSetup = null;
                Signing.Current = null;
                _settings.Save();
                await RefreshSigningAsync();
            };
            _signingPanel.Children.Add(disableBtn);
        }
        else
        {
            _signingPanel.Children.Add(new TextBlock { Text = "Derzeit ausgeschaltet. Wähle eine Methode zum Aktivieren:", Opacity = 0.78 });
        }

        var discovery = await Signing.DiscoverAsync();
        foreach (var opt in discovery.Options)
        {
            var o = opt;
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8, 12, 8),
                IsEnabled = o.IsUsable,
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = o.Title, FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = o.Detail, FontSize = 11.5, Opacity = 0.72, TextWrapping = TextWrapping.Wrap }
                    }
                }
            };
            btn.Click += async (_, _) =>
            {
                try
                {
                    var setup = o.Setup ?? Signing.MakeZadurKey();
                    _settings.SigningSetup = setup;
                    Signing.Current = setup;
                    _settings.Save();
                    if (AppViewModel.Shared.Session is { } s)
                        s.Book.RegisterSigner(setup);
                    await RefreshSigningAsync();
                }
                catch (Exception ex) { await WindowHelper.ShowMessageAsync(Content.XamlRoot, "Hinweis", ex.Message); }
            };
            _signingPanel.Children.Add(btn);
        }
    }

    private void RebuildTsaPanel()
    {
        _tsaPanel.Children.Clear();
        foreach (var tsa in _settings.TimestampAuthorities)
        {
            var t = tsa;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = t.Name, FontWeight = FontWeights.SemiBold, FontSize = 13 },
                    new TextBlock { Text = t.Url, FontSize = 11.5, Opacity = 0.7 }
                }
            });

            var testBtn = new Button { Content = "Prüfen", FontSize = 12 };
            testBtn.Click += async (_, _) =>
            {
                testBtn.IsEnabled = false;
                try
                {
                    var probe = System.Security.Cryptography.SHA256.HashData("zadur-tsa-test"u8);
                    var stamped = await new TimestampClient().StampAsync(probe, t);
                    await WindowHelper.ShowMessageAsync(Content.XamlRoot, "Zeitstempel-Dienst OK",
                        $"{t.Name} antwortet korrekt.\nZeit: {stamped.Time.ToLocalTime():dd.MM.yyyy HH:mm:ss}");
                }
                catch (Exception ex)
                {
                    await WindowHelper.ShowMessageAsync(Content.XamlRoot, "Zeitstempel-Dienst nicht erreichbar", ex.Message);
                }
                finally { testBtn.IsEnabled = true; }
            };
            Grid.SetColumn(testBtn, 1);
            row.Children.Add(testBtn);

            if (_settings.TimestampAuthorities.Count > 1)
            {
                var delBtn = new Button { Content = "Entfernen", FontSize = 12 };
                delBtn.Click += (_, _) =>
                {
                    _settings.TimestampAuthorities.Remove(t);
                    _settings.Save();
                    RebuildTsaPanel();
                };
                Grid.SetColumn(delBtn, 2);
                row.Children.Add(delBtn);
            }

            _tsaPanel.Children.Add(row);
        }

        var addTsa = new Button { Content = "+ Eigenen Zeitstempel-Dienst hinzufügen …" };
        addTsa.Click += async (_, _) =>
        {
            var url = await WindowHelper.PromptTextAsync(Content.XamlRoot, "Zeitstempel-Dienst", "HTTPS-Adresse (RFC 3161):", "", "https://...", "Hinzufügen");
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return;
            _settings.TimestampAuthorities.Add(new TimestampAuthority(uri.Host, uri.ToString()));
            _settings.Save();
            RebuildTsaPanel();
        };
        _tsaPanel.Children.Add(addTsa);
    }

    private UIElement BuildWindowsTab()
    {
        var panel = new StackPanel { Padding = new Thickness(8, 12, 8, 24), Spacing = 16, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };

        panel.Children.Add(new TextBlock { Text = "Standardordner für neue Bücher", FontWeight = FontWeights.SemiBold });
        var folderRow = new Grid { ColumnSpacing = 8 };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var folderBox = new TextBox { Text = _settings.BooksFolder, IsReadOnly = true };
        var pickBtn = new Button { Content = "Ordner wählen …" };
        pickBtn.Click += async (_, _) =>
        {
            var picked = await WindowHelper.PickFolderAsync(this, "Standardordner wählen");
            if (picked is not null)
            {
                _settings.BooksFolder = picked;
                _settings.Save();
                folderBox.Text = picked;
            }
        };
        Grid.SetColumn(pickBtn, 1);
        folderRow.Children.Add(folderBox);
        folderRow.Children.Add(pickBtn);
        panel.Children.Add(folderRow);

        panel.Children.Add(new TextBlock { Text = "Windows-Explorer-Integration", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        panel.Children.Add(new TextBlock
        {
            Text = "Fügt im Windows-Explorer den Kontextmenü-Eintrag „Mit Zadur öffnen“ für .crea- und .stet-Buchordner hinzu (nur für deinen Benutzer, ohne Administratorrechte).",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78
        });

        var shellRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var regBtn = new Button { Content = "Im Explorer registrieren" };
        regBtn.Click += async (_, _) =>
        {
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Zadur.exe");
            var ico = Path.Combine(AppContext.BaseDirectory, "Assets", "Zadur.ico");
            var ok = WindowsShell.RegisterPerUserShellIntegration(exe, ico);
            await WindowHelper.ShowMessageAsync(Content.XamlRoot, "Explorer-Integration",
                ok ? "„Mit Zadur öffnen“ wurde für .crea- und .stet-Ordner registriert." : "Konnte nicht in die Windows-Registrierung geschrieben werden.");
        };

        var unregBtn = new Button { Content = "Eintrag entfernen" };
        unregBtn.Click += async (_, _) =>
        {
            WindowsShell.UnregisterPerUserShellIntegration();
            await WindowHelper.ShowMessageAsync(Content.XamlRoot, "Explorer-Integration", "Der Kontextmenü-Eintrag wurde entfernt.");
        };
        shellRow.Children.Add(regBtn);
        shellRow.Children.Add(unregBtn);
        panel.Children.Add(shellRow);

        return panel;
    }
}
