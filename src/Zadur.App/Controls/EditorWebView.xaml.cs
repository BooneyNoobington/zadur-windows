using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Model;
using Zadur.Core.Platform;

namespace Zadur.App.Controls;

public sealed partial class EditorWebView : UserControl, IEditorBridge
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private BookSession? _session;
    private bool _initialized;
    private bool _isReady;
    private int _miniFrom;
    private int _miniTo;
    private string _miniText = string.Empty;

    public bool IsReady => _isReady;

    public event Action? EditorReady;
    public event Action? EscapePressed;
    public event Action<string, WikiKind>? CreateWikiEntryRequested;

    public EditorWebView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => HideMiniToolbar();
    }

    public void SetCardRounded(bool rounded)
    {
        WebView.Margin = rounded ? new Thickness(4) : new Thickness(0);
    }

    public void BindSession(BookSession? session)
    {
        _session = session;
        HideMiniToolbar();
        if (_isReady && session is not null)
            _ = session.AttachEditorAsync(this);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            var userData = Path.Combine(AppPaths.AppDataFolder, "WebView2");
            Directory.CreateDirectory(userData);
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, userData, null);
            await WebView.EnsureCoreWebView2Async(env);
            WebView.DefaultBackgroundColor = Microsoft.UI.Colors.Transparent;

            var core = WebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;

            var editorDir = Path.Combine(AppContext.BaseDirectory, "editor");
            if (!Directory.Exists(editorDir) || !File.Exists(Path.Combine(editorDir, "index.html")))
            {
                ShowFallback($"Editor-Dateien fehlen in: {editorDir}");
                return;
            }

            core.SetVirtualHostNameToFolderMapping(
                "zadur.editor",
                editorDir,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationStarting += (_, navArgs) =>
            {
                if (!navArgs.Uri.StartsWith("https://zadur.editor/", StringComparison.OrdinalIgnoreCase))
                    navArgs.Cancel = true;
            };

            core.Navigate("https://zadur.editor/index.html");
        }
        catch (Exception ex)
        {
            ShowFallback($"WebView2 konnte nicht gestartet werden: {ex.Message}");
        }
    }

    private void ShowFallback(string msg)
    {
        WebView.Visibility = Visibility.Collapsed;
        HideMiniToolbar();
        FallbackPanel.Visibility = Visibility.Visible;
        FallbackMessage.Text = msg;
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var tProp) ? tProp.GetString() : null;
            if (string.IsNullOrEmpty(type)) return;

            switch (type)
            {
                case "ready":
                    _isReady = true;
                    EditorReady?.Invoke();
                    if (_session is not null)
                        _ = _session.AttachEditorAsync(this);
                    break;

                case "changed":
                    _session?.OnEditorChanged();
                    break;

                case "stats":
                    var words = root.TryGetProperty("words", out var w) ? w.GetInt32() : 0;
                    var chars = root.TryGetProperty("characters", out var c) ? c.GetInt32() : 0;
                    _session?.OnEditorStats(words, chars);
                    break;

                case "activity":
                    _session?.OnEditorActivity();
                    break;

                case "format":
                    var italic = root.TryGetProperty("italic", out var it) && it.GetBoolean();
                    var bold = root.TryGetProperty("bold", out var bo) && bo.GetBoolean();
                    var quote = root.TryGetProperty("quote", out var qu) && qu.GetBoolean();
                    _session?.OnEditorFormatChanged(new EditorFormatState(italic, bold, quote));
                    break;

                case "openWiki":
                    HideMiniToolbar();
                    if (root.TryGetProperty("id", out var idProp) && idProp.GetString() is { Length: > 0 } wikiId)
                        _session?.OnEditorOpenWiki(wikiId);
                    break;

                case "escape":
                    HideMiniToolbar();
                    EscapePressed?.Invoke();
                    break;

                case "selectionToolbar":
                    HandleSelectionToolbar(root);
                    break;

                case "contextMenu":
                    HideMiniToolbar();
                    var req = new EditorContextMenuRequest(
                        Text: root.TryGetProperty("text", out var tx) ? tx.GetString() ?? "" : "",
                        WikiId: root.TryGetProperty("wikiId", out var wk) && wk.ValueKind == JsonValueKind.String ? wk.GetString() : null,
                        From: root.TryGetProperty("from", out var fr) ? fr.GetInt32() : 0,
                        To: root.TryGetProperty("to", out var to) ? to.GetInt32() : 0,
                        X: root.TryGetProperty("x", out var xp) ? xp.GetDouble() : 0,
                        Y: root.TryGetProperty("y", out var yp) ? yp.GetDouble() : 0);
                    ShowContextMenu(req);
                    break;
            }
        }
        catch
        {
            // Ignore malformed JS messages
        }
    }

    // -------------------------------------------------------------------------
    // Word-style floating selection mini-toolbar

    private void HandleSelectionToolbar(JsonElement root)
    {
        var visible = root.TryGetProperty("visible", out var vis) && vis.GetBoolean();
        if (!visible || _session is null || _session.ComparingVersion is not null)
        {
            HideMiniToolbar();
            return;
        }

        _miniFrom = root.TryGetProperty("from", out var fr) ? fr.GetInt32() : 0;
        _miniTo = root.TryGetProperty("to", out var to) ? to.GetInt32() : 0;
        _miniText = (root.TryGetProperty("text", out var tx) ? tx.GetString() ?? "" : "").Trim();
        var x = (root.TryGetProperty("x", out var xp) ? xp.GetDouble() : 0) + WebView.Margin.Left;
        var y = (root.TryGetProperty("y", out var yp) ? yp.GetDouble() : 0) + WebView.Margin.Top;

        if (_miniTo <= _miniFrom || string.IsNullOrEmpty(_miniText))
        {
            HideMiniToolbar();
            return;
        }

        var canWiki = _miniText.Length <= 80 && !_miniText.Contains('\n');
        MiniWikiSep.Visibility = canWiki ? Visibility.Visible : Visibility.Collapsed;
        MiniWikiBtn.Visibility = canWiki ? Visibility.Visible : Visibility.Collapsed;

        MiniToolbar.Visibility = Visibility.Visible;
        MiniToolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var barW = MiniToolbar.DesiredSize.Width > 0 ? MiniToolbar.DesiredSize.Width : 230;
        var barH = MiniToolbar.DesiredSize.Height > 0 ? MiniToolbar.DesiredSize.Height : 36;

        var hostW = RootGrid.ActualWidth;
        var hostH = RootGrid.ActualHeight;

        var left = Math.Clamp(x - barW / 2.0, 10, Math.Max(10, hostW - barW - 10));
        var top = y - barH - 12;
        if (top < 10)
            top = Math.Min(y + 28, Math.Max(10, hostH - barH - 10));

        Canvas.SetLeft(MiniToolbar, left);
        Canvas.SetTop(MiniToolbar, top);
    }

    public void HideMiniToolbar()
    {
        if (MiniToolbar.Visibility != Visibility.Collapsed)
            MiniToolbar.Visibility = Visibility.Collapsed;
    }

    private async void OnMiniFormatClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string kind) return;
        var from = _miniFrom;
        var to = _miniTo;
        HideMiniToolbar();
        await FormatAsync(kind, from, to);
        await FocusAsync();
    }

    private void OnMiniWikiFlyoutOpening(object? sender, object e)
    {
        MiniWikiFlyout.Items.Clear();
        if (_session is null || string.IsNullOrEmpty(_miniText)) return;

        var word = _miniText;
        var existing = _session.WikiEntries.FirstOrDefault(w =>
            w.Names.Any(n => string.Equals(n, word, StringComparison.OrdinalIgnoreCase)));
        if (existing is not null)
        {
            var openItem = new MenuFlyoutItem { Text = $"„{existing.Title}“ im Wiki öffnen" };
            openItem.Click += (_, _) =>
            {
                HideMiniToolbar();
                _session.OnEditorOpenWiki(existing.Id);
            };
            MiniWikiFlyout.Items.Add(openItem);
            MiniWikiFlyout.Items.Add(new MenuFlyoutSeparator());
        }

        foreach (var kind in Enum.GetValues<WikiKind>())
        {
            var k = kind;
            var item = new MenuFlyoutItem { Text = $"Als {k.Singular()} anlegen" };
            item.Click += (_, _) =>
            {
                HideMiniToolbar();
                CreateWikiEntryRequested?.Invoke(word, k);
            };
            MiniWikiFlyout.Items.Add(item);
        }
    }

    // -------------------------------------------------------------------------
    // Native WinUI 3 Context Menu

    private void ShowContextMenu(EditorContextMenuRequest req)
    {
        if (_session is null) return;
        var flyout = new MenuFlyout();
        var word = req.Text.Trim();
        var hasWord = !string.IsNullOrEmpty(word) && !word.Contains('\n');

        // 1. Apostrophe hint (German)
        var hint = _session.CurrentHints.FirstOrDefault(h => h.Range.Start <= req.From && h.Range.End >= req.To && h.Range.Length > 0);
        if (hint is not null)
        {
            var hintItem = new MenuFlyoutItem
            {
                Text = $"Ersetzen durch „{hint.Suggestion}“ ({hint.Reason})",
                FontWeight = FontWeights.SemiBold
            };
            hintItem.Click += async (_, _) => await ReplaceRangeAsync(hint.Range.Start, hint.Range.End, hint.Suggestion);
            flyout.Items.Add(hintItem);
            flyout.Items.Add(new MenuFlyoutSeparator());
        }
        // 2. Windows Spell Checker suggestions
        else if (hasWord && !word.Contains(' ') && _session.SpellChecker.IsMisspelled(word))
        {
            var guesses = _session.SpellChecker.Guesses(word, max: 5);
            if (guesses.Count > 0)
            {
                foreach (var g in guesses)
                {
                    var suggestion = g;
                    var item = new MenuFlyoutItem { Text = suggestion, FontWeight = FontWeights.SemiBold };
                    item.Click += async (_, _) => await ReplaceRangeAsync(req.From, req.To, suggestion);
                    flyout.Items.Add(item);
                }
                flyout.Items.Add(new MenuFlyoutSeparator());
            }

            var allowItem = new MenuFlyoutItem { Text = $"„{word}“ für dieses Buch erlauben" };
            allowItem.Click += (_, _) => _session.AllowWord(word);
            flyout.Items.Add(allowItem);

            var ignoreItem = new MenuFlyoutItem { Text = "Ignorieren" };
            ignoreItem.Click += (_, _) => _session.IgnoreWord(word);
            flyout.Items.Add(ignoreItem);

            var learnItem = new MenuFlyoutItem { Text = "Ins Windows-Wörterbuch aufnehmen" };
            learnItem.Click += (_, _) => _session.LearnWord(word);
            flyout.Items.Add(learnItem);

            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        // 3. Wiki actions
        if (!string.IsNullOrEmpty(req.WikiId))
        {
            var entry = _session.WikiEntries.FirstOrDefault(w => w.Id == req.WikiId);
            var openWiki = new MenuFlyoutItem { Text = $"„{entry?.Title ?? word}“ im Wiki öffnen" };
            openWiki.Click += (_, _) => _session.OnEditorOpenWiki(req.WikiId);
            flyout.Items.Add(openWiki);
            flyout.Items.Add(new MenuFlyoutSeparator());
        }
        else if (hasWord && word.Length <= 80)
        {
            var sub = new MenuFlyoutSubItem { Text = $"„{word}“ ins Wiki aufnehmen" };
            foreach (var kind in Enum.GetValues<WikiKind>())
            {
                var k = kind;
                var subItem = new MenuFlyoutItem { Text = k.Singular() };
                subItem.Click += (_, _) => CreateWikiEntryRequested?.Invoke(word, k);
                sub.Items.Add(subItem);
            }
            flyout.Items.Add(sub);
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        // 4. Formatting
        var fmtItems = new (string Label, string Kind)[]
        {
            ("Kursiv", "italic"),
            ("Fett", "bold"),
            ("Zitat", "quote"),
            ("Kommentar einfügen", "comment"),
            ("TODO einfügen", "todo")
        };
        foreach (var (label, kind) in fmtItems)
        {
            var k = kind;
            var item = new MenuFlyoutItem { Text = label };
            item.Click += async (_, _) => await FormatAsync(k, req.From, req.To);
            flyout.Items.Add(item);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        // 5. Clipboard
        var cutItem = new MenuFlyoutItem { Text = "Ausschneiden" };
        cutItem.IsEnabled = req.To > req.From;
        cutItem.Click += async (_, _) =>
        {
            var pkg = new DataPackage();
            pkg.SetText(req.Text);
            Clipboard.SetContent(pkg);
            await ReplaceRangeAsync(req.From, req.To, "");
        };
        flyout.Items.Add(cutItem);

        var copyItem = new MenuFlyoutItem { Text = "Kopieren" };
        copyItem.IsEnabled = req.To > req.From;
        copyItem.Click += (_, _) =>
        {
            var pkg = new DataPackage();
            pkg.SetText(req.Text);
            Clipboard.SetContent(pkg);
        };
        flyout.Items.Add(copyItem);

        var pasteItem = new MenuFlyoutItem { Text = "Einfügen" };
        pasteItem.Click += async (_, _) =>
        {
            try
            {
                var content = Clipboard.GetContent();
                if (content.Contains(StandardDataFormats.Text))
                {
                    var clipText = await content.GetTextAsync();
                    await ReplaceRangeAsync(req.From, req.To, clipText.Replace("\r\n", "\n"));
                }
            }
            catch { /* ignore */ }
        };
        flyout.Items.Add(pasteItem);

        flyout.ShowAt(WebView, new FlyoutShowOptions
        {
            Position = new Point(req.X, req.Y)
        });
    }

    // -------------------------------------------------------------------------
    // IEditorBridge implementation

    private async Task<string?> ExecAsync(string script)
    {
        if (!_isReady || WebView.CoreWebView2 is null) return null;
        if (!DispatcherQueue.HasThreadAccess)
        {
            var tcs = new TaskCompletionSource<string?>();
            DispatcherQueue.TryEnqueue(async () =>
            {
                try { tcs.TrySetResult(await WebView.ExecuteScriptAsync(script)); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });
            return await tcs.Task;
        }
        return await WebView.ExecuteScriptAsync(script);
    }

    public async Task LoadAsync(string text)
    {
        HideMiniToolbar();
        await ExecAsync($"window.zadur?.load({JsonSerializer.Serialize(text)})");
    }

    public async Task<string> GetTextAsync()
    {
        var raw = await ExecAsync("window.zadur?.getText() ?? ''");
        if (string.IsNullOrEmpty(raw) || raw == "null") return string.Empty;
        return JsonSerializer.Deserialize<string>(raw) ?? string.Empty;
    }

    public async Task ReplaceTextAsync(string text) =>
        await ExecAsync($"window.zadur?.replaceText({JsonSerializer.Serialize(text)})");

    public async Task SelectAsync(int from, int to) =>
        await ExecAsync($"window.zadur?.select({from}, {to})");

    public async Task RevealAsync(int from, int to) =>
        await ExecAsync($"window.zadur?.reveal({from}, {to})");

    public async Task ReplaceRangeAsync(int from, int to, string text) =>
        await ExecAsync($"window.zadur?.replaceRange({from}, {to}, {JsonSerializer.Serialize(text)})");

    public async Task ReplaceRangesAsync(IReadOnlyList<TextRange> ranges, string text)
    {
        var payload = ranges.Select(r => new { from = r.Start, to = r.End }).ToList();
        await ExecAsync($"window.zadur?.replaceRanges({JsonSerializer.Serialize(payload, JsonOpts)}, {JsonSerializer.Serialize(text)})");
    }

    public async Task SetSearchMatchesAsync(IReadOnlyList<TextRange> matches, int currentIndex)
    {
        var payload = matches.Select(r => new { from = r.Start, to = r.End }).ToList();
        await ExecAsync($"window.zadur?.setSearchMatches({JsonSerializer.Serialize(payload, JsonOpts)}, {currentIndex})");
    }

    public async Task FormatAsync(string kind, int? from = null, int? to = null)
    {
        if (from.HasValue && to.HasValue)
            await ExecAsync($"window.zadur?.format({JsonSerializer.Serialize(kind)}, {from.Value}, {to.Value})");
        else
            await ExecAsync($"window.zadur?.format({JsonSerializer.Serialize(kind)})");
    }

    public async Task InsertCommentAsync(string comment) =>
        await ExecAsync($"window.zadur?.insertComment({JsonSerializer.Serialize(comment)})");

    public async Task CommentRangeAsync(int from, int to, string comment) =>
        await ExecAsync($"window.zadur?.commentRange({from}, {to}, {JsonSerializer.Serialize(comment)})");

    public async Task SetCommentAuthorAsync(string? author) =>
        await ExecAsync($"window.zadur?.setCommentAuthor({JsonSerializer.Serialize(author)})");

    public async Task SetWikiTermsAsync(IReadOnlyList<WikiEntry> entries)
    {
        var terms = new List<object>();
        foreach (var e in entries)
        {
            var facts = e.Facts.Select(f => new[] { f.Key, f.Value }).ToList();
            foreach (var name in e.Names)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                terms.Add(new
                {
                    name,
                    id = e.Id,
                    title = e.Title,
                    kind = e.Kind.Singular(),
                    facts,
                    summary = e.Summary,
                    notMeant = e.NotMeant.Count > 0 ? e.NotMeant : null
                });
            }
        }
        await ExecAsync($"window.zadur?.setWikiTerms({JsonSerializer.Serialize(terms, JsonOpts)})");
    }

    public async Task SetMisspellingsAsync(IReadOnlyList<(TextRange Range, string Word)> misspellings, IReadOnlyList<SpellingHint> hints)
    {
        var list = new List<object>(misspellings.Count + hints.Count);
        foreach (var (range, word) in misspellings)
            list.Add(new { from = range.Start, to = range.End, word });
        foreach (var h in hints)
            list.Add(new { from = h.Range.Start, to = h.Range.End, word = h.Word, kind = "hint" });
        await ExecAsync($"window.zadur?.setMisspellings({JsonSerializer.Serialize(list, JsonOpts)})");
    }

    public async Task ApplySettingsAsync(AppSettings settings, Manifest manifest)
    {
        var patch = new
        {
            font = settings.EditorFont,
            fontSize = settings.EditorFontSize,
            lineHeight = settings.EditorLineHeight,
            columnWidth = settings.EditorColumnWidth,
            quotes = manifest.EffectiveQuoteStyle.ToYamlValue(),
            language = manifest.Language,
            showComments = settings.ShowComments,
            focusMode = settings.FocusMode,
            showWikiTerms = settings.ShowWikiTerms
        };
        await ExecAsync($"window.zadur?.setSettings({JsonSerializer.Serialize(patch, JsonOpts)})");
    }

    public async Task SetThemeAsync(string theme) =>
        await ExecAsync($"window.zadur?.setTheme?.({JsonSerializer.Serialize(theme)})");

    public async Task<string> SelectedTextAsync()
    {
        var raw = await ExecAsync("window.zadur?.selectedText() ?? ''");
        if (string.IsNullOrEmpty(raw) || raw == "null") return string.Empty;
        return JsonSerializer.Deserialize<string>(raw) ?? string.Empty;
    }

    public async Task FocusAsync() =>
        await ExecAsync("window.zadur?.focus()");
}
