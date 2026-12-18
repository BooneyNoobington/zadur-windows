# Zadur für Windows

Ein natives Windows-11-Schreibprogramm für lange Texte (Romane, Sachbücher, Manuskripte) mit vollständigem, verzweigbarem Verlauf, Experimenten, Wiki, Zeitleiste, Schreibstatistik, Feedback-Postfach, kryptografischer Signatur und RFC-3161-Zeitstempeln – portiert aus dem offenen [Zadur / Stet](https://github.com/BooneyNoobington/stet)-Projekt.

## Highlights der Windows-Portierung

- **Echtes Windows 11 Fluent 2 UI (WinUI 3 & .NET 10)**:
  - `MicaAlt`-Hintergrund (`MicaKind.BaseAlt`) mit erhabener, abgerundeter Manuskript-Blattkarte und Windows-Systemakzentfarbe.
  - **Integrierte Titelleiste (44 px)** mit `Datei`-Menü, Schnellzugriff (`Sichern`, `Fassung`, `Abgleichen`), `?` Hilfe und `⚙` Einstellungen – plus einzeiliger **Simplified Fluent Ribbon** mit In-Window-Ansichtsumschalter (`Schreiben`, `Wiki`, `Verlauf`, `Zeitleiste`, `Statistik`).
  - **Windows-11-Startseite**: 4 Schnellstart-Karten + durchsuchbare Kachel-/Listenansicht der letzten Bücher.
  - **Transparenter MicaAlt-Navigator** mit 3-px-Windows-Akzentstreifen für die aktive Szene, rechtsseitige **Werkzeugleiste (Tool Rail)** mit ausblendbarem Aufgabenbereich (`Details`, `Verlauf`, `Notizen`, `Feedback`), Word-artige **Schwebende Auswahl-Minisymbolleiste** und interaktive **Statusleiste mit Live-Textzoom**.
  - **Integrierte Ansichten mit Pop-out**: Wiki, Grafischer Verlauf, Zeitleiste, Schreibstatistik, Rechtschreibung, Hilfe und Windows-11-`SettingsCard`-Einstellungen öffnen sich direkt im Hauptfenster – und lassen sich per Klick (*„In eigenem Fenster öffnen“*) für Zweitmonitore auskoppeln.
- **Keine Vorinstallationen für Schreibende (Bundled MinGit + Installer)**:
  - Offizielles **MinGit** (`git-for-windows`, SHA-256-geprüft) wird direkt im Release-Paket und im deutschen **Inno-Setup-6-Installer** (`Zadur-Setup-*-win-x64.exe`, benutzerbezogene Installation ohne Adminrechte) mitgeliefert – weder `.NET 10` noch `Git für Windows` müssen separat installiert werden.
- **Ruhiger Schreib-Editor (CodeMirror 6 via WebView2)**: Typografische Anführungszeichen (`»…«`, `„…“`, `“…”`), Live-Preview, CriticMarkup-Kommentare & TODOs, dezente Wiki-Unterstreichung mit Fakten-Karte bei Hover und `Strg`-Klick, Fokusmodus mit Schreibmaschinen-Scrollen.
- **Native Windows-Rechtschreibprüfung**: Verwendet die eingebaute Windows Spell Checking API (`ISpellCheckerFactory`) pro Buch isoliert, inklusive Wiki-Namen (samt Genitiv), Buch-Wörterliste und deutschen Apostroph-Hinweisen – ohne das Windows-Wörterbuch zu verschmutzen.
- **Volle `.crea`- & `.stet`-Kompatibilität**: Bücher sind offene Ordner aus UTF-8-Markdown (LF-Zeilenenden) + YAML (`manuscript.yaml`) mit erhaltenen unbekannten Schlüsseln, `Crea-` & `Stet-` Trailern/Notizen, `.crea.zip` / `.stet.zip` Backups und kompatiblen Urheber-Nachweisen.
- **Sichere Windows-Plattformintegration**:
  - Passwörter und Tokens in der **Windows-Anmeldeinformationsverwaltung** (DPAPI) statt in Buchdateien; eigener Named-Pipe-Askpass-Helfer (`Zadur.Askpass.exe`).
  - **RepositoryGuard** bereinigt gefährliche `.git/config`-Einträge beim Öffnen fremder Bücher automatisch.
  - Cloud-Ordner-Warnung für OneDrive, Dropbox, Nextcloud, iCloud Drive, Google Drive, Syncthing und Windows Cloud Files.
  - Signatur per eigenem Ed25519-Zadur-Schlüssel (NTFS-Benutzer-ACL), Windows OpenSSH-Agent, S/MIME-Zertifikat oder Gpg4win.
  - Export in 6 Formate (`PDF – Manuskript`, `PDF – Buch`, `ePUB`, `Word (.docx)`, `OpenDocument (.odt)`, `Markdown`) mit On-Demand-Download für Pandoc und Typst (SHA-256-geprüft).

## Voraussetzungen

### Für Anwender:innen (Installer / Release-ZIP)
- Windows 10 (1809+) oder Windows 11 (64-Bit / x64)
- Microsoft Edge WebView2-Laufzeit (auf Windows 11 vorinstalliert)
- **.NET 10 und Git für Windows werden NICHT benötigt** – beides ist im Paket enthalten.

### Zum Selbstbauen aus dem Quellcode
- [.NET 10 SDK](https://dotnet.microsoft.com/) (oder neuer)
- [Node.js](https://nodejs.org/) (nur zum Neubauen des `Zadur.Editor`-Bundles)
- Optional: [Inno Setup 6](https://jrsoftware.org/isinfo.php) (zum Erstellen von `Zadur-Setup-*-win-x64.exe`)

## Bauen, Testen und Paketieren

```powershell
# Alles bauen, Unit-Tests ausführen und Selbsttest starten
.\scripts\build.ps1 -RunTests -RunSelfTest

# Eigenständiges Release-ZIP + optionalen Inno-Setup-Installer (inkl. .NET 10, Windows App SDK & MinGit) bauen
.\scripts\package-release.ps1 -Version 1.2.0-beta.2
```

## Projektstruktur

- `src/Zadur.Core` – Plattformunabhängige Kernbibliothek (Crea-Format, Typografie, CriticMarkup, Wiki, Zeitleiste, Statistik, 3-Wege-Merge, ZIP/Backup-Prüfung, Ed25519/SSH/CMS/RFC-3161-Krypto, Git-Engine mit MinGit-Unterstützung, Export/Import, Windows-Plattformdienste)
- `src/Zadur.App` – Native WinUI-3-Desktop-App im Fluent-2-Design (Start-Hub, Integrierte Titelleiste + Simplified Ribbon, 4-Spalten-Arbeitsbereich mit Tool Rail & Statusleiste, WebView2-Editor-Brücke mit Auswahl-Minisymbolleiste, eingebettete & auskoppelbare Ansichten, alle Dialoge)
- `src/Zadur.Editor` – CodeMirror-6-Editor (TypeScript/esbuild)
- `src/Zadur.Askpass` – Nativer Windows Named-Pipe-Helfer für `GIT_ASKPASS` und `SSH_ASKPASS`
- `installer/Zadur.iss` – Deutsches Inno-Setup-6-Installationsskript (benutzerbezogene Installation ohne Adminrechte)
- `scripts/fetch-mingit.ps1` – SHA-256-geprüfter Download von offiziellem MinGit (`git-for-windows`)
- `tests/Zadur.Core.Tests` – Automatisierte xUnit-v3-Tests für Modelle, Krypto, ZIP, Git, Sync, Merge, Word-Import und Askpass

## Lizenz

GNU General Public License v3.0 – siehe [LICENSE](LICENSE) und [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
