# Zadur für Windows – v1.2.0-beta.1 (Tester-Release)

Erste vollständige Windows-11-Portierung von **Zadur** (ehemals **Stet**), nativ entwickelt mit **WinUI 3**, **.NET 10** und **WebView2**.

## Schnellstart für Tester:innen

1. **Entpacken**: Lade `Zadur-1.2.0-beta.1-win-x64.zip` herunter und entpacke den gesamten Ordner (z. B. nach `C:\Programme-Lokal\Zadur\` oder in deinen Benutzerordner – **nicht** direkt aus der ZIP-Vorschau starten).
2. **Voraussetzungen**:
   - Windows 10 (1809+) oder Windows 11 (64-Bit / x64)
   - [Git für Windows](https://git-scm.com/download/win) muss installiert sein
   - Microsoft Edge WebView2-Laufzeit (unter Windows 11 bereits vorinstalliert)
   - **.NET 10 wird NICHT benötigt** – die Laufzeitumgebung und das Windows App SDK sind im Paket vollständig enthalten.
3. **Starten**: Doppelklick auf `Zadur.exe`.
   - *Hinweis zu Windows SmartScreen*: Da diese Testversion noch nicht mit einem kostenpflichtigen Code-Signing-Zertifikat signiert ist, kann Windows beim ersten Start *„Der Computer wurde durch Windows geschützt“* anzeigen → **Weitere Informationen** → **Trotzdem ausführen**.
4. **Ausprobieren**: Klicke auf dem Startbildschirm auf **Beispielbuch ansehen**, um *„Ein Sommer am See“* mit Rückblende, Kommentaren, Wiki, Meilenstein und Experiment zu erstellen.

## Was bereits funktioniert

- **HiDPI-scharfe WinUI-3-Oberfläche**: Per-Monitor-V2-DPI-Skalierung (scharf auf 4K/5K-Displays), Mica-Hintergrund, Hell/Dunkel/System-Design, eigene Titelleiste und native Windows-Menüleiste mit Windows-Tastenkürzeln (`Strg`, `Alt`, `Umschalt`, `F3`, `F1`).
- **CodeMirror-6-Schreibeditor**: Typografische Anführungszeichen (`»…«`, `„…“`, `“…”`), Live-Preview, CriticMarkup-Kommentare & TODOs, Wiki-Erkennung mit Fakten-Karte und `Strg`-Klick, Fokusmodus (`Strg+Umschalt+F`).
- **Native Windows-Rechtschreibprüfung**: Isolierte Windows-Wörterbuch-Prüfung pro Buch inklusive Wiki-Namen (samt Genitiv), Buch-Wörterliste, deutschen Apostroph-Hinweisen und Ganzbuch-Prüfung (`Strg+Umschalt+R`).
- **Volle `.crea`- und `.stet`-Kompatibilität**: Bücher lassen sich direkt zwischen macOS/iOS-Zadur und Windows-Zadur austauschen (UTF-8 ohne BOM, LF-Zeilenenden, unbekannte YAML-Schlüssel bleiben erhalten).
- **Verlauf, Experimente & Konfliktlösung**: Automatisches Speichern, bewusste Versionen (`Strg+S`) mit Notiz-Toast, 10-Minuten-Schnappschüsse, Szenen-Vergleich mit wortgenauem Diff, grafischer Verlauf (`Strg+Alt+Y`), Experimente & zeilenweise Konfliktlösung ohne Git-Markierungen.
- **Wiki, Zeitleiste, Statistik & Feedback**: Figuren/Orte/Begriffe-Wiki (`Strg+Alt+W`), Zeitleiste mit Rückblenden-Diagramm (`Strg+Alt+L`), Schreibstatistik (`Strg+Alt+S`), Feedback-Postfach inklusive direktem Word-`.docx`-Kommentarimport (ohne Word/Pandoc).
- **Export, Backups, Server-Abgleich & Urheber-Nachweise**:
  - Export als PDF (Manuskript & Buch), ePUB, Word (`.docx`), ODT und Markdown (mit On-Demand-Download für Pandoc & Typst inklusive SHA-256-Prüfung).
  - Geprüfte `.crea.zip`-Backups & automatische tägliche Backups.
  - Server-Abgleich per SSH-Schlüssel oder Passwort/Token (sicher in der Windows-Anmeldeinformationsverwaltung + Named-Pipe-Askpass).
  - Kryptografische Version-Signatur (Ed25519 / Windows OpenSSH-Agent / S/MIME / Gpg4win), RFC-3161-Zeitstempel und exportierbare Nachweis-Archive.

## Bekannte Hinweise für diese Beta

- **Unsignierte `.exe`**: Noch kein Windows-Code-Signing-Zertifikat (SmartScreen-Warnung beim ersten Start).
- **Explorer-Kontextmenü**: Kann unter *Datei → Einstellungen → Bücher & Windows* pro Benutzer (ohne Adminrechte) aktiviert werden.
- **Feedback erwünscht**: Bei Fehlern öffne bitte *Hilfe → Problembericht erstellen …* – der Bericht enthält nur technische Eckdaten (keine Buchtitel, Texte oder persönlichen Pfade).
