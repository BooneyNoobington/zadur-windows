using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Books;
using Zadur.Core.Model;
using Zadur.Core.Platform;

namespace Zadur.App.Views.Dialogs;

public sealed class ServerDialog : ContentDialog
{
    private readonly BookSession _session;
    private readonly TextBox _urlBox;
    private readonly TextBlock _portHint;
    private readonly TextBox _userBox;
    private readonly PasswordBox _passBox;
    private readonly TextBlock _keyInfo;
    private readonly TextBlock _statusText;
    private SshKey? _ownKey;

    public ServerDialog(BookSession session)
    {
        _session = session;
        Title = "Server-Abgleich";
        PrimaryButtonText = "Verbinden & abgleichen";
        CloseButtonText = "Schließen";
        DefaultButton = ContentDialogButton.Primary;

        _urlBox = new TextBox
        {
            Header = "Server-Adresse (SSH oder HTTPS)",
            Text = session.RemoteUrl ?? "",
            PlaceholderText = "z. B. git@server.de:autor/mein-buch.git oder https://…",
            MinWidth = 440
        };
        _portHint = new TextBlock { FontSize = 11.5, Opacity = 0.78, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        _urlBox.TextChanged += (_, _) =>
        {
            var sug = ServerAddress.SuggestionForPortInShortForm(_urlBox.Text);
            if (sug is not null)
            {
                _portHint.Text = $"Tipp: Bei eigenem Port besser „{sug}“ verwenden.";
                _portHint.Visibility = Visibility.Visible;
            }
            else
            {
                _portHint.Visibility = Visibility.Collapsed;
            }
        };

        _userBox = new TextBox { Header = "Benutzername (optional, für HTTPS / Passwort-SSH)", PlaceholderText = "Optional" };
        _passBox = new PasswordBox { Header = "Passwort / Token (wird sicher in der Windows-Anmeldeinformationsverwaltung gespeichert)" };

        _keyInfo = new TextBlock { FontSize = 12, Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
        _statusText = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };

        var keyBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var createKeyBtn = new Button { Content = "Eigenen SSH-Schlüssel anlegen" };
        var copyPubBtn = new Button { Content = "Öffentlichen Schlüssel kopieren", IsEnabled = false };
        createKeyBtn.Click += async (_, _) =>
        {
            try
            {
                _ownKey = await _session.Book.CreateZadurKeyAsync();
                UpdateKeyUi(copyPubBtn);
                _statusText.Text = "SSH-Schlüssel für dieses Buch angelegt. Füge den öffentlichen Schlüssel auf dem Server (z. B. als Deploy Key) ein.";
            }
            catch (Exception ex) { _statusText.Text = ex.Message; }
        };
        copyPubBtn.Click += (_, _) =>
        {
            if (_ownKey is null) return;
            var pkg = new DataPackage();
            pkg.SetText(_ownKey.PublicKey);
            Clipboard.SetContent(pkg);
            _statusText.Text = "Öffentlicher SSH-Schlüssel in die Zwischenablage kopiert.";
        };
        keyBtns.Children.Add(createKeyBtn);
        keyBtns.Children.Add(copyPubBtn);

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var testBtn = new Button { Content = "Verbindung prüfen" };
        testBtn.Click += async (_, _) => await ProbeAsync();
        var createRepoBtn = new Button { Content = "Auf SSH-Server anlegen" };
        createRepoBtn.Click += async (_, _) => await CreateRemoteRepoAsync();
        var disconnectBtn = new Button { Content = "Trennen", Visibility = session.RemoteUrl is not null ? Visibility.Visible : Visibility.Collapsed };
        disconnectBtn.Click += async (_, _) =>
        {
            await _session.Book.DisconnectAsync();
            _urlBox.Text = "";
            disconnectBtn.Visibility = Visibility.Collapsed;
            _statusText.Text = "Verbindung zum Server getrennt (Buch bleibt lokal unverändert).";
        };
        actionRow.Children.Add(testBtn);
        actionRow.Children.Add(createRepoBtn);
        actionRow.Children.Add(disconnectBtn);

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(_urlBox);
        panel.Children.Add(_portHint);
        panel.Children.Add(_userBox);
        panel.Children.Add(_passBox);
        panel.Children.Add(_keyInfo);
        panel.Children.Add(keyBtns);
        panel.Children.Add(actionRow);
        panel.Children.Add(_statusText);
        Content = new ScrollViewer { MaxHeight = 460, Content = panel };

        Loaded += async (_, _) =>
        {
            _ownKey = await _session.Book.ZadurKeyAsync();
            UpdateKeyUi(copyPubBtn);
        };
        PrimaryButtonClick += OnConnectClick;
    }

    private void UpdateKeyUi(Button copyBtn)
    {
        if (_ownKey is not null)
        {
            _keyInfo.Text = $"Eigener Buch-SSH-Schlüssel aktiv: {_ownKey.Fingerprint}";
            copyBtn.IsEnabled = true;
        }
        else
        {
            _keyInfo.Text = "Kein eigener Buch-Schlüssel (nutzt Standard-SSH oder Passwort-Anmeldung).";
            copyBtn.IsEnabled = false;
        }
    }

    private ServerLogin? BuildLogin() =>
        !string.IsNullOrWhiteSpace(_userBox.Text) && !string.IsNullOrEmpty(_passBox.Password)
            ? new ServerLogin(_userBox.Text.Trim(), _passBox.Password)
            : null;

    private async Task ProbeAsync()
    {
        if (string.IsNullOrWhiteSpace(_urlBox.Text)) return;
        _statusText.Text = "Prüfe Server …";
        try
        {
            var check = await _session.Book.CheckRemoteAsync(_urlBox.Text.Trim(), BuildLogin());
            _statusText.Text = check switch
            {
                RemoteCheck.Empty => "✓ Server erreichbar und leer – bereit für das erste Hochladen.",
                RemoteCheck.SameBook sb => $"✓ Dasselbe Buch erkannt (du bist {sb.Ahead} voraus, {sb.Behind} zurück).",
                _ => "⚠ Auf dem Server liegt ein anderes Projekt."
            };
        }
        catch (Exception ex) { _statusText.Text = ex.Message; }
    }

    private async Task CreateRemoteRepoAsync()
    {
        if (string.IsNullOrWhiteSpace(_urlBox.Text)) return;
        _statusText.Text = "Lege Repository per SSH an …";
        try
        {
            await Book.CreateRepositoryAsync(_urlBox.Text.Trim(), BuildLogin(), _ownKey?.SshCommand);
            _statusText.Text = "✓ Repository auf dem Server angelegt. Du kannst jetzt verbinden.";
        }
        catch (Exception ex) { _statusText.Text = ex.Message; }
    }

    private async void OnConnectClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(_urlBox.Text)) { args.Cancel = true; return; }
        var deferral = args.GetDeferral();
        try
        {
            _statusText.Text = "Verbinde und gleiche ab …";
            await _session.PersistAsync();
            await _session.Book.ConnectAsync(_urlBox.Text.Trim(), AppViewModel.Shared.Settings.DeviceId, BuildLogin());
            await _session.RefreshMetadataAsync();
            _session.ShowToast("Mit dem Server verbunden und abgeglichen.");
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            _statusText.Text = ex.Message;
        }
        finally
        {
            deferral.Complete();
        }
    }
}

public sealed class CloneDialog : ContentDialog
{
    private readonly Window _owner;
    private readonly TextBox _urlBox;
    private readonly TextBox _nameBox;
    private readonly TextBox _folderBox;
    private readonly TextBox _userBox;
    private readonly PasswordBox _passBox;

    public string ServerUrl => _urlBox.Text.Trim();
    public string DestinationDir
    {
        get
        {
            var stem = string.IsNullOrWhiteSpace(_nameBox.Text) ? "Buch" : WindowHelper.SanitizeFileName(_nameBox.Text.Trim());
            return Path.Combine(_folderBox.Text.Trim(), stem + Book.FileExtension);
        }
    }
    public SshKey? SelectedKey => null;
    public ServerLogin? Login =>
        !string.IsNullOrWhiteSpace(_userBox.Text) && !string.IsNullOrEmpty(_passBox.Password)
            ? new ServerLogin(_userBox.Text.Trim(), _passBox.Password)
            : null;

    public CloneDialog(Window owner, string defaultFolder)
    {
        _owner = owner;
        Title = "Buch vom Server holen";
        PrimaryButtonText = "Holen";
        CloseButtonText = "Abbrechen";
        DefaultButton = ContentDialogButton.Primary;

        _urlBox = new TextBox { Header = "Server-Adresse", PlaceholderText = "git@server.de:autor/buch.git oder https://…", MinWidth = 420 };
        _nameBox = new TextBox { Header = "Lokaler Ordnername", PlaceholderText = "z. B. Mein Roman" };
        _urlBox.TextChanged += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_nameBox.Text))
            {
                var last = _urlBox.Text.Trim().TrimEnd('/').Split('/', ':').LastOrDefault() ?? "";
                if (last.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) last = last[..^4];
                if (last.EndsWith(".crea", StringComparison.OrdinalIgnoreCase)) last = last[..^5];
                if (!string.IsNullOrWhiteSpace(last)) _nameBox.PlaceholderText = last;
            }
        };

        _folderBox = new TextBox { Text = defaultFolder, IsReadOnly = true };
        var pickBtn = new Button { Content = "Ändern …" };
        pickBtn.Click += async (_, _) =>
        {
            var f = await WindowHelper.PickFolderAsync(_owner, "Zielordner wählen");
            if (f is not null) _folderBox.Text = f;
        };
        var folderRow = new Grid { ColumnSpacing = 8 };
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        folderRow.Children.Add(_folderBox);
        Grid.SetColumn(pickBtn, 1);
        folderRow.Children.Add(pickBtn);

        _userBox = new TextBox { Header = "Benutzername (optional)", PlaceholderText = "Nur bei Passwort/Token-Anmeldung" };
        _passBox = new PasswordBox { Header = "Passwort / Token (optional)" };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(_urlBox);
        panel.Children.Add(_nameBox);
        panel.Children.Add(new TextBlock { Text = "Zielordner", FontSize = 13 });
        panel.Children.Add(folderRow);
        panel.Children.Add(_userBox);
        panel.Children.Add(_passBox);
        Content = panel;

        PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(_urlBox.Text)) args.Cancel = true;
            if (string.IsNullOrWhiteSpace(_nameBox.Text) && !string.IsNullOrWhiteSpace(_nameBox.PlaceholderText))
                _nameBox.Text = _nameBox.PlaceholderText;
        };
    }
}

public sealed class NewFeedbackDialog : ContentDialog
{
    private readonly Window _owner;
    private readonly BookSession _session;
    private readonly TextBox _fromBox;
    private readonly TextBox _refersBox;
    private readonly TextBox _bodyBox;
    private readonly List<string> _attachments = [];
    private readonly TextBlock _attLabel = new() { FontSize = 12, Opacity = 0.75 };

    public NewFeedbackDialog(Window owner, BookSession session)
    {
        _owner = owner;
        _session = session;

        Title = "Rückmeldung erfassen";
        PrimaryButtonText = "Speichern";
        CloseButtonText = "Abbrechen";
        DefaultButton = ContentDialogButton.Primary;

        _fromBox = new TextBox { Header = "Von wem?", PlaceholderText = "z. B. Gisela, Lektorat …", MinWidth = 400 };
        _refersBox = new TextBox { Header = "Bezug (optional)", PlaceholderText = "z. B. Erste Fassung, Kapitel 1–3" };
        _bodyBox = new TextBox { Header = "Rückmeldung", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, PlaceholderText = "Notizen, E-Mail-Text oder Stichpunkte …" };

        var addAttBtn = new Button { Content = "+ Anhang hinzufügen (PDF, Bild, Text …)" };
        addAttBtn.Click += async (_, _) =>
        {
            var path = await WindowHelper.PickOpenFileAsync(_owner, [".pdf", ".docx", ".jpg", ".jpeg", ".png", ".txt", ".md"]);
            if (path is null) return;
            _attachments.Add(path);
            _attLabel.Text = $"{_attachments.Count} Anhang: {string.Join(", ", _attachments.Select(Path.GetFileName))}";
        };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(_fromBox);
        panel.Children.Add(_refersBox);
        panel.Children.Add(_bodyBox);
        panel.Children.Add(addAttBtn);
        panel.Children.Add(_attLabel);
        Content = panel;

        PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(_fromBox.Text)) { args.Cancel = true; return; }
            _session.Book.Feedback.Add(
                from: _fromBox.Text.Trim(),
                received: DateOnly.FromDateTime(DateTime.Now),
                refersTo: string.IsNullOrWhiteSpace(_refersBox.Text) ? null : _refersBox.Text.Trim(),
                text: _bodyBox.Text.Replace("\r\n", "\n"),
                attachmentSourcePaths: _attachments);
        };
    }
}

public sealed class ImportWordDialog : ContentDialog
{
    private readonly Window _owner;
    private readonly BookSession _session;
    private readonly TextBox _fromBox;
    private readonly TextBlock _previewText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private string? _docxPath;
    private List<WordComment> _comments = [];

    public ImportWordDialog(Window owner, BookSession session)
    {
        _owner = owner;
        _session = session;

        Title = "Word-Kommentare (.docx) importieren";
        PrimaryButtonText = "Ins Postfach übernehmen";
        CloseButtonText = "Abbrechen";
        DefaultButton = ContentDialogButton.Primary;
        IsPrimaryButtonEnabled = false;

        _fromBox = new TextBox { Header = "Absender:in", PlaceholderText = "Name der Testleserin / des Lektors", MinWidth = 400 };
        var pickBtn = new Button { Content = "Word-Datei (.docx) wählen …" };
        pickBtn.Click += async (_, _) => await PickDocxAsync();

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = "Zadur liest die Kommentare direkt aus der .docx-Datei (ohne Word oder Pandoc) und legt sie im Feedback-Postfach ab. Dort kannst du jeden Kommentar mit einem Klick an die passende Stelle im Manuskript setzen.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
            FontSize = 12.5
        });
        panel.Children.Add(pickBtn);
        panel.Children.Add(_previewText);
        panel.Children.Add(_fromBox);
        Content = panel;

        PrimaryButtonClick += (_, args) =>
        {
            if (_docxPath is null || _comments.Count == 0) { args.Cancel = true; return; }
            var senderName = string.IsNullOrWhiteSpace(_fromBox.Text)
                ? (_comments.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Author))?.Author ?? "Word-Rückgabe")
                : _fromBox.Text.Trim();
            _session.Book.Feedback.Add(
                from: senderName,
                received: DateOnly.FromDateTime(DateTime.Now),
                refersTo: Path.GetFileName(_docxPath),
                text: $"{_comments.Count} Kommentar(e) aus „{Path.GetFileName(_docxPath)}“ importiert.",
                attachmentSourcePaths: [_docxPath],
                wordComments: _comments);
        };
    }

    private async Task PickDocxAsync()
    {
        var path = await WindowHelper.PickOpenFileAsync(_owner, [".docx"]);
        if (path is null) return;
        try
        {
            var found = WordDocument.Comments(path);
            _docxPath = path;
            _comments = found.Select(f => f.Comment).ToList();
            if (_comments.Count == 0)
            {
                _previewText.Text = $"In „{Path.GetFileName(path)}“ wurden keine Word-Kommentare gefunden.";
                IsPrimaryButtonEnabled = false;
                return;
            }
            var authors = _comments.Select(c => c.Author).Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().ToList();
            if (string.IsNullOrWhiteSpace(_fromBox.Text) && authors.Count > 0)
                _fromBox.Text = string.Join(", ", authors);
            _previewText.Text = $"✓ {_comments.Count} Kommentar(e) in „{Path.GetFileName(path)}“ gefunden" +
                                (authors.Count > 0 ? $" (von {string.Join(", ", authors)})." : ".");
            IsPrimaryButtonEnabled = true;
        }
        catch (Exception ex)
        {
            _previewText.Text = $"Fehler beim Lesen der .docx-Datei: {ex.Message}";
            IsPrimaryButtonEnabled = false;
        }
    }
}
