using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Crypto;
using Zadur.Core.Platform;

namespace Zadur.App.Views;

/// <summary>
/// Authentic Windows 11 Settings page using stacked SettingsCard rows on MicaAlt.
/// Hosted either embedded inside MainWindow or popped out in SettingsWindow.
/// </summary>
public sealed class SettingsPanel : UserControl
{
    private readonly Func<Task> _onEditorSettingsChanged;
    private readonly Func<Window?> _hostWindow;
    private readonly AppSettings _settings = AppViewModel.Shared.Settings;
    private readonly StackPanel _signingPanel = new() { Spacing = 8 };
    private readonly StackPanel _tsaPanel = new() { Spacing = 8 };

    public SettingsPanel(Func<Task> onEditorSettingsChanged, Func<Window?>? hostWindow = null)
    {
        _onEditorSettingsChanged = onEditorSettingsChanged;
        _hostWindow = hostWindow ?? (() => App.MainWindowInstance);

        var root = new StackPanel
        {
            Padding = new Thickness(28, 20, 28, 36),
            Spacing = 8,
            MaxWidth = 820,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        // ── Section 1: Darstellung & Editor ──────────────────────────────────
        root.Children.Add(SectionHeading("Darstellung & Editor", first: true));

        // Theme card
        var themeCombo = new ComboBox { MinWidth = 220 };
        var themes = new[] { ("system", "Windows-Einstellung"), ("light", "Hell"), ("dark", "Dunkel") };
        foreach (var (_, lbl) in themes) themeCombo.Items.Add(lbl);
        themeCombo.SelectedIndex = Math.Max(0, Array.FindIndex(themes, t => t.Item1 == _settings.Theme));
        themeCombo.SelectionChanged += (_, _) =>
        {
            if (themeCombo.SelectedIndex < 0) return;
            AppViewModel.Shared.SetTheme(themes[themeCombo.SelectedIndex].Item1);
        };
        root.Children.Add(SettingsCard("\uE790", "App-Design", "Passt helles oder dunkles Erscheinungsbild an Windows an.", themeCombo));

        // Font family card
        var fontCombo = new ComboBox { MinWidth = 220 };
        var fonts = new[]
        {
            ("serif", "Serif (Sitka Text / Georgia)"),
            ("sans", "Serifenlos (Segoe UI)"),
            ("mono", "Schreibmaschine (Cascadia)")
        };
        foreach (var (_, lbl) in fonts) fontCombo.Items.Add(lbl);
        fontCombo.SelectedIndex = Math.Max(0, Array.FindIndex(fonts, f => f.Item1 == _settings.EditorFont));
        fontCombo.SelectionChanged += async (_, _) =>
        {
            if (fontCombo.SelectedIndex < 0) return;
            _settings.EditorFont = fonts[fontCombo.SelectedIndex].Item1;
            _settings.Save();
            await _onEditorSettingsChanged();
        };
        root.Children.Add(SettingsCard("\uE8D2", "Schriftart im Manuskript", "Gilt für den Editor – der Buch-Export nutzt eigene Buchsatz-Schriften.", fontCombo));

        // Font size card
        var sizeValText = new TextBlock
        {
            Text = $"{_settings.EditorFontSize} px",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 42,
            TextAlignment = TextAlignment.Right
        };
        var sizeSlider = new Slider { Minimum = 13, Maximum = 30, Value = _settings.EditorFontSize, Width = 170, VerticalAlignment = VerticalAlignment.Center };
        sizeSlider.ValueChanged += async (_, _) =>
        {
            _settings.EditorFontSize = (int)sizeSlider.Value;
            sizeValText.Text = $"{_settings.EditorFontSize} px";
            _settings.Save();
            await _onEditorSettingsChanged();
        };
        root.Children.Add(SettingsCard("\uE8E9", "Schriftgröße", "Lässt sich auch direkt unten rechts in der Statusleiste anpassen.",
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { sizeSlider, sizeValText } }));

        // Line height card
        var lhValText = new TextBlock
        {
            Text = $"{_settings.EditorLineHeight:F2}",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 42,
            TextAlignment = TextAlignment.Right
        };
        var lhSlider = new Slider { Minimum = 1.2, Maximum = 2.2, StepFrequency = 0.05, Value = _settings.EditorLineHeight, Width = 170, VerticalAlignment = VerticalAlignment.Center };
        lhSlider.ValueChanged += async (_, _) =>
        {
            _settings.EditorLineHeight = Math.Round(lhSlider.Value, 2);
            lhValText.Text = $"{_settings.EditorLineHeight:F2}";
            _settings.Save();
            await _onEditorSettingsChanged();
        };
        root.Children.Add(SettingsCard("\uE8FD", "Zeilenabstand", "Abstand zwischen den Zeilen im Schreibbereich.",
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { lhSlider, lhValText } }));

        // Column width card
        var colValText = new TextBlock
        {
            Text = $"{_settings.EditorColumnWidth} em",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 42,
            TextAlignment = TextAlignment.Right
        };
        var colSlider = new Slider { Minimum = 26, Maximum = 56, Value = _settings.EditorColumnWidth, Width = 170, VerticalAlignment = VerticalAlignment.Center };
        colSlider.ValueChanged += async (_, _) =>
        {
            _settings.EditorColumnWidth = (int)colSlider.Value;
            colValText.Text = $"{_settings.EditorColumnWidth} em";
            _settings.Save();
            await _onEditorSettingsChanged();
        };
        root.Children.Add(SettingsCard("\uE76F", "Textspalten-Breite", "Maximale Zeilenlänge auf dem Manuskriptblatt.",
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { colSlider, colValText } }));

        // Spell check card
        var spellToggle = new ToggleSwitch { IsOn = _settings.CheckSpelling, OnContent = "Ein", OffContent = "Aus" };
        spellToggle.Toggled += (_, _) =>
        {
            _settings.CheckSpelling = spellToggle.IsOn;
            _settings.Save();
            AppViewModel.Shared.Session?.ScheduleSpellCheck(0);
        };
        root.Children.Add(SettingsCard("\uF87B", "Rechtschreibprüfung beim Tippen", "Nutzt die in Windows installierten Sprachwörterbücher sowie Buch- und Wiki-Begriffe.", spellToggle));

        // Wiki underline card
        var wikiToggle = new ToggleSwitch { IsOn = _settings.ShowWikiTerms, OnContent = "Ein", OffContent = "Aus" };
        wikiToggle.Toggled += async (_, _) =>
        {
            _settings.ShowWikiTerms = wikiToggle.IsOn;
            _settings.Save();
            await _onEditorSettingsChanged();
        };
        root.Children.Add(SettingsCard("\uE82D", "Wiki-Begriffe dezent hervorheben", "Zeigt bekannte Figuren, Orte und Begriffe beim Überfahren mit Steckbrief-Vorschau.", wikiToggle));

        // Daily goal card
        var goalBox = new NumberBox { Minimum = 0, Value = _settings.DailyWordGoal, Width = 140, PlaceholderText = "0 = aus" };
        goalBox.LostFocus += (_, _) =>
        {
            _settings.DailyWordGoal = double.IsNaN(goalBox.Value) ? 0 : Math.Max(0, (int)goalBox.Value);
            _settings.Save();
            _ = _onEditorSettingsChanged();
        };
        root.Children.Add(SettingsCard("\uE9D2", "Tagesziel (Wörter)", "Wird in der Statusleiste und der Schreibstatistik verfolgt (0 zum Deaktivieren).", goalBox));

        // ── Section 2: Signatur & Zeitstempel ────────────────────────────────
        root.Children.Add(SectionHeading("Signatur & Zeitstempel (Urheberschaft)"));

        var signingCard = new Border
        {
            Padding = new Thickness(16, 14, 16, 14),
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 10,
                        Children =
                        {
                            new FontIcon { Glyph = "\uE8D7", FontSize = 18, Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"] },
                            new StackPanel
                            {
                                Spacing = 2,
                                Children =
                                {
                                    new TextBlock { Text = "Versionen kryptografisch signieren", FontSize = 14, FontWeight = FontWeights.SemiBold },
                                    new TextBlock
                                    {
                                        Text = "Eigenen Zadur-Schlüssel (Ed25519), Windows OpenSSH-Agent, S/MIME-Zertifikat oder Gpg4win nutzen.",
                                        FontSize = 12,
                                        Opacity = 0.72,
                                        TextWrapping = TextWrapping.Wrap
                                    }
                                }
                            }
                        }
                    },
                    _signingPanel
                }
            }
        };
        root.Children.Add(signingCard);

        var tsToggle = new ToggleSwitch { IsOn = _settings.TimestampsEnabled, OnContent = "Ein", OffContent = "Aus" };
        tsToggle.Toggled += (_, _) =>
        {
            _settings.TimestampsEnabled = tsToggle.IsOn;
            _settings.Save();
        };
        root.Children.Add(SettingsCard("\uE823", "Tägliche Zeitstempel automatisch holen (RFC 3161)", "Beweist unabhängig, zu welchem Zeitpunkt eine Manuskript-Version existiert hat.", tsToggle));

        var tsaCard = new Border
        {
            Padding = new Thickness(16, 12, 16, 14),
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Zeitstempel-Dienste (TSA)", FontSize = 13.5, FontWeight = FontWeights.SemiBold },
                    _tsaPanel
                }
            }
        };
        root.Children.Add(tsaCard);
        RebuildTsaPanel();

        // ── Section 3: Bücher & Windows ──────────────────────────────────────
        root.Children.Add(SectionHeading("Bücher & Windows"));

        var folderValue = new TextBlock
        {
            Text = _settings.BooksFolder,
            FontSize = 12,
            Opacity = 0.75,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 340
        };
        var pickBtn = new Button { Content = "Ordner ändern …" };
        pickBtn.Click += async (_, _) =>
        {
            var win = _hostWindow();
            if (win is null) return;
            var picked = await WindowHelper.PickFolderAsync(win, "Standardordner wählen");
            if (picked is not null)
            {
                _settings.BooksFolder = picked;
                _settings.Save();
                folderValue.Text = picked;
            }
        };
        root.Children.Add(SettingsCard("\uE8B7", "Standardordner für neue Bücher", _settings.BooksFolder,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { folderValue, pickBtn } }));

        var shellBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var regBtn = new Button { Content = "Registrieren" };
        regBtn.Click += async (_, _) =>
        {
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Zadur.exe");
            var ico = Path.Combine(AppContext.BaseDirectory, "Assets", "Zadur.ico");
            var ok = WindowsShell.RegisterPerUserShellIntegration(exe, ico);
            await WindowHelper.ShowMessageAsync(XamlRoot, "Explorer-Integration",
                ok ? "„Mit Zadur öffnen“ wurde für .crea- und .stet-Ordner registriert." : "Konnte nicht in die Windows-Registrierung geschrieben werden.");
        };
        var unregBtn = new Button { Content = "Entfernen" };
        unregBtn.Click += async (_, _) =>
        {
            WindowsShell.UnregisterPerUserShellIntegration();
            await WindowHelper.ShowMessageAsync(XamlRoot, "Explorer-Integration", "Der Kontextmenü-Eintrag wurde entfernt.");
        };
        shellBtns.Children.Add(regBtn);
        shellBtns.Children.Add(unregBtn);
        root.Children.Add(SettingsCard("\uEC50", "Windows-Explorer-Kontextmenü", "Zeigt „Mit Zadur öffnen“ im Rechtsklickmenü für .crea- und .stet-Ordner (ohne Adminrechte).", shellBtns));

        var gitEngine = Tools.IsUsingBundledGit
            ? "Integriertes MinGit (keine externe Installation nötig)"
            : (Tools.GitExecutable is { } g ? $"System-Git ({g})" : "Nicht gefunden");
        root.Children.Add(SettingsCard("\uE946", "Verlaufs-Engine", gitEngine,
            new TextBlock
            {
                Text = Tools.IsUsingBundledGit ? "Integriert ✓" : "System",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.78,
                VerticalAlignment = VerticalAlignment.Center
            }));

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = root
        };
        _ = RefreshSigningAsync();
    }

    private static TextBlock SectionHeading(string title, bool first = false) => new()
    {
        Text = title,
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(2, first ? 2 : 18, 0, 4)
    };

    private static Border SettingsCard(string glyph, string title, string description, FrameworkElement control)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.85
        };

        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.Normal });
        textStack.Children.Add(new TextBlock { Text = description, FontSize = 12, Opacity = 0.68, TextWrapping = TextWrapping.Wrap });

        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(textStack, 1);
        Grid.SetColumn(control, 2);

        grid.Children.Add(icon);
        grid.Children.Add(textStack);
        grid.Children.Add(control);

        return new Border
        {
            Padding = new Thickness(16, 13, 16, 13),
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            Child = grid
        };
    }

    private async Task RefreshSigningAsync()
    {
        _signingPanel.Children.Clear();
        var current = _settings.SigningSetup;

        if (current is not null)
        {
            var activeRow = new Grid { ColumnSpacing = 12 };
            activeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            activeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            activeRow.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = $"Aktiv: {current.Label}", FontWeight = FontWeights.SemiBold, FontSize = 13 },
                    new TextBlock { Text = current.Fingerprint, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), FontSize = 11.5, Opacity = 0.72 }
                }
            });

            var disableBtn = new Button { Content = "Ausschalten", VerticalAlignment = VerticalAlignment.Center };
            disableBtn.Click += async (_, _) =>
            {
                _settings.SigningSetup = null;
                Signing.Current = null;
                _settings.Save();
                await RefreshSigningAsync();
            };
            Grid.SetColumn(disableBtn, 1);
            activeRow.Children.Add(disableBtn);

            _signingPanel.Children.Add(new Border
            {
                Padding = new Thickness(12, 9, 12, 9),
                CornerRadius = new CornerRadius(5),
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                Child = activeRow
            });
        }
        else
        {
            _signingPanel.Children.Add(new TextBlock { Text = "Derzeit ausgeschaltet. Wähle eine Methode zum Aktivieren:", FontSize = 12.5, Opacity = 0.72 });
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
                CornerRadius = new CornerRadius(5),
                IsEnabled = o.IsUsable,
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = o.Title, FontWeight = FontWeights.SemiBold, FontSize = 13 },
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
                catch (Exception ex) { await WindowHelper.ShowMessageAsync(XamlRoot, "Hinweis", ex.Message); }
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
                    new TextBlock { Text = t.Url, FontSize = 11.5, Opacity = 0.68 }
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
                    await WindowHelper.ShowMessageAsync(XamlRoot, "Zeitstempel-Dienst OK",
                        $"{t.Name} antwortet korrekt.\nZeit: {stamped.Time.ToLocalTime():dd.MM.yyyy HH:mm:ss}");
                }
                catch (Exception ex)
                {
                    await WindowHelper.ShowMessageAsync(XamlRoot, "Zeitstempel-Dienst nicht erreichbar", ex.Message);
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
            var url = await WindowHelper.PromptTextAsync(XamlRoot, "Zeitstempel-Dienst", "HTTPS-Adresse (RFC 3161):", "", "https://...", "Hinzufügen");
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return;
            _settings.TimestampAuthorities.Add(new TimestampAuthority(uri.Host, uri.ToString()));
            _settings.Save();
            RebuildTsaPanel();
        };
        _tsaPanel.Children.Add(addTsa);
    }
}

public sealed class SettingsWindow : Window
{
    public SettingsWindow(Func<Task> onEditorSettingsChanged)
    {
        WindowHelper.ConfigureWindow(this, "Einstellungen – Zadur", 820, 680);
        Content = new SettingsPanel(onEditorSettingsChanged, () => this);
    }
}
