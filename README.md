# Zadur für Windows

Ein natives Windows-11-Schreibprogramm für lange Texte (Romane, Sachbücher, Manuskripte) mit vollständigem, verzweigbarem Verlauf, Experimenten, Wiki, Zeitleiste, Schreibstatistik, Feedback-Postfach, kryptografischer Signatur und RFC-3161-Zeitstempeln – portiert aus dem offenen [Zadur / Stet](https://github.com/BooneyNoobington/stet)-Projekt.

## Highlights der Windows-Portierung

- **Natives Windows 11 UI (WinUI 3 & .NET 10)**: Mica-Hintergrund, eigene Titelleiste, native Windows-Menüleiste (`Datei`, `Bearbeiten`, `Format`, `Buch`, `Fassung`, `Ansicht`, `Hilfe`), Windows-Tastenkürzel (`Strg`/`Alt`/`Umschalt`/`F3`/`F1`), native Dateidialoge und optionaler Explorer-Kontextmenü-Eintrag *„Mit Zadur öffnen“*.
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

- Windows 10 (1809+) oder Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/) (oder neuer)
- [Git für Windows](https://git-scm.com/download/win)
- Microsoft Edge WebView2-Laufzeit (auf Windows 11 vorinstalliert)
- [Node.js](https://nodejs.org/) (nur zum Neubauen des `Zadur.Editor`-Bundles)

## Bauen, Testen und Starten

```powershell
# Alles bauen, Unit-Tests ausführen und Selbsttest starten
.\scripts\build.ps1 -RunTests -RunSelfTest
```

Oder einzeln:

```powershell
# 1. Editor-Bundle bauen
cd src\Zadur.Editor
npm.cmd ci
npm.cmd run build
cd ..\..

# 2. Lösung bauen
dotnet restore Zadur.sln -p:Platform=x64
dotnet build src\Zadur.App\Zadur.App.csproj -p:Platform=x64 --no-restore

# 3. Starten
.\src\Zadur.App\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\Zadur.exe

# 4. Headless-Selbsttest
.\src\Zadur.App\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\Zadur.exe --selftest

# 5. Eigenständiges Release-ZIP für Tester bauen (inkl. .NET 10 & Windows App SDK)
.\scripts\package-release.ps1 -Version 1.2.0-beta.1
```

## Projektstruktur

- `src/Zadur.Core` – Plattformunabhängige Kernbibliothek (Crea-Format, Typografie, CriticMarkup, Wiki, Zeitleiste, Statistik, 3-Wege-Merge, ZIP/Backup-Prüfung, Ed25519/SSH/CMS/RFC-3161-Krypto, Git-Engine, Export/Import, Windows-Plattformdienste)
- `src/Zadur.App` – Native WinUI-3-Desktop-App (Bookshelf, 3-Spalten-Arbeitsbereich, WebView2-Editor-Brücke, 8 Zweitfenster, alle Dialoge)
- `src/Zadur.Editor` – CodeMirror-6-Editor (TypeScript/esbuild)
- `src/Zadur.Askpass` – Nativer Windows Named-Pipe-Helfer für `GIT_ASKPASS` und `SSH_ASKPASS`
- `tests/Zadur.Core.Tests` – Automatisierte xUnit-v3-Tests für Modelle, Krypto, ZIP, Git, Sync, Merge, Word-Import und Askpass

## Lizenz

GNU General Public License v3.0 – siehe [LICENSE](LICENSE) und [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
