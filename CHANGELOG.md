# Changelog

## [1.2.0-beta.1] – 2026-12-18

### Hinzugefügt
- Vollständige Windows-11-Portierung von Zadur auf Basis von .NET 10, WinUI 3 (Windows App SDK 2.7) und WebView2.
- `Zadur.Core`: Komplette `.crea`- und `.stet`-Formatkompatibilität, Typografie, CriticMarkup, Wiki, Zeitleiste, Schreibstatistik, 3-Wege-Merge, ZIP/Backup-Prüfung, Ed25519/SSH/CMS/RFC-3161-Krypto, Nachweis-Export, Git-Engine mit `RepositoryGuard`, Export (PDF/ePUB/DOCX/ODT/Markdown) & Import.
- `Zadur.App`: Bookshelf-Startansicht, 3-Spalten-Arbeitsbereich, CodeMirror-6-Editor in WebView2, native Windows-Rechtschreibprüfung (`ISpellCheckerFactory`), 8 Zweitfenster (Wiki, Grafischer Verlauf, Zeitleiste, Statistik, Rechtschreibung, Hilfe, Einstellungen, Konfliktlösung) und alle Dialoge.
- `Zadur.Askpass`: Nativer Windows Named-Pipe-Helfer für `GIT_ASKPASS` und `SSH_ASKPASS` zusammen mit der Windows-Anmeldeinformationsverwaltung.
- `PerMonitorV2`-HiDPI-Manifest und DPI-skalierte Fenstergrößen für scharfe Darstellung auf 4K/5K-Displays.
- `Zadur.Core.Tests`: 29 automatisierte xUnit-v3-Tests.
- Release-Paketierungsskript (`scripts/package-release.ps1`) sowie GitHub-Actions-Workflows für CI und Releases.
