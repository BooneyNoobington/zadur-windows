# Changelog

## [1.2.0-beta.2] – 2026-12-18

### Hinzugefügt
- **Integriertes MinGit (Zero-Dependency-Betrieb)**: Offizielles `MinGit` (`v2.56.1.windows.2`, SHA-256-geprüft) wird automatisch über `scripts/fetch-mingit.ps1` heruntergeladen und in Release-Pakete sowie den Installer eingebettet. `Tools.GitExecutable` bevorzugt das eingebettete `git\cmd\git.exe` – Schreibende müssen Git für Windows nicht mehr installieren.
- **Deutscher Windows-Installer (Inno Setup 6)**: Neues Installationsskript `installer/Zadur.iss` für eine schnelle, benutzerbezogene Installation ohne Administratorrechte (Startmenü, optionales Desktop-Symbol, optionaler Explorer-Kontextmenü-Eintrag *„Mit Zadur öffnen“* für `.crea`/`.stet`). Die GitHub-Actions-Release-Pipeline erstellt ab sofort sowohl `Zadur-Setup-*-win-x64.exe` als auch das portable ZIP.
- **Schwebende Auswahl-Minisymbolleiste**: Markierter Text im Editor blendet direkt darüber eine dezente Fluent-2-Leiste für *Kursiv*, *Fett*, *Zitat*, *Kommentar*, *TODO* und *Wiki* ein.
- **Interaktive Statusleiste mit Live-Textzoom**: Klickbare Wortzahl-/Ziel-Anzeigen (öffnen Statistik/Details), Sprachanzeige (öffnet Rechtschreibprüfung) sowie Word-artiger Live-Textzoom (`− 100 % +`) unten rechts.

### Geändert (Windows 11 Fluent 2 Redesign)
- **`MicaAlt`-Hintergrund & Karten-Tiefe**: Umstellung auf `MicaKind.BaseAlt` mit erhabener, abgerundeter Manuskript-Blattkarte, transparenten Nebenflächen und Windows-Systemakzentfarbe für die Bedienoberfläche (Zadur-Ochsenblutrot/Pergament bleiben bewusst für Buchcover und literarische Marker reserviert).
- **Integrierte Titelleiste + einzeiliger Simplified Fluent Ribbon**: Die bisher dreistöckige Kopfleiste (Titelleiste + Menüleiste + Symbolleiste) wurde in eine 44-px-Titelleiste (`Datei`-Menü, `Sichern`, `Fassung`, `Abgleichen`, `?`, `⚙`) und einen kompakten, einzeiligen Simplified Ribbon zusammengefasst.
- **Windows-11-Startseite**: Das hölzerne Bücherregal wurde durch einen nativen Fluent-2-Start-Hub mit 4 Schnellstart-Karten, Live-Suche und Kachel-/Listenansicht ersetzt.
- **Navigator, Tool Rail & ausblendbarer Aufgabenbereich**: Transparenter MicaAlt-Navigator mit Windows-11-Akzentstreifen (3 px) für aktive Szenen; rechtsseitige Werkzeugleiste (Tool Rail) mit offenen Notiz-/Feedback-Zählern und schließbarem Aufgabenbereich statt permanentem 4-Tab-Inspektor.
- **Integrierte Ansichten + Windows-11-Einstellungen**: Wiki, Grafischer Verlauf, Zeitleiste, Schreibstatistik, Rechtschreibung, Hilfe und neu gestaltete Windows-11-`SettingsCard`-Einstellungen öffnen sich direkt im Hauptfenster mit *„Zurück zum Manuskript“* und *„In eigenem Fenster öffnen“* (für Zweitmonitore).

## [1.2.0-beta.1] – 2026-12-18

### Hinzugefügt
- Vollständige Windows-11-Portierung von Zadur auf Basis von .NET 10, WinUI 3 (Windows App SDK 2.7) und WebView2.
- `Zadur.Core`: Komplette `.crea`- und `.stet`-Formatkompatibilität, Typografie, CriticMarkup, Wiki, Zeitleiste, Schreibstatistik, 3-Wege-Merge, ZIP/Backup-Prüfung, Ed25519/SSH/CMS/RFC-3161-Krypto, Nachweis-Export, Git-Engine mit `RepositoryGuard`, Export (PDF/ePUB/DOCX/ODT/Markdown) & Import.
- `Zadur.App`: Bookshelf-Startansicht, 3-Spalten-Arbeitsbereich, CodeMirror-6-Editor in WebView2, native Windows-Rechtschreibprüfung (`ISpellCheckerFactory`), 8 Zweitfenster (Wiki, Grafischer Verlauf, Zeitleiste, Statistik, Rechtschreibung, Hilfe, Einstellungen, Konfliktlösung) und alle Dialoge.
- `Zadur.Askpass`: Nativer Windows Named-Pipe-Helfer für `GIT_ASKPASS` und `SSH_ASKPASS` zusammen mit der Windows-Anmeldeinformationsverwaltung.
- `PerMonitorV2`-HiDPI-Manifest und DPI-skalierte Fenstergrößen für scharfe Darstellung auf 4K/5K-Displays.
- `Zadur.Core.Tests`: 29 automatisierte xUnit-v3-Tests.
- Release-Paketierungsskript (`scripts/package-release.ps1`) sowie GitHub-Actions-Workflows für CI und Releases.
