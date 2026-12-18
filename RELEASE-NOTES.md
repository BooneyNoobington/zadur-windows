# Zadur für Windows – v1.2.0-beta.2

Großes Update für **Zadur für Windows**: **Keine Git-Vorinstallation mehr nötig** dank integriertem MinGit, eigener deutscher **Windows-Installer** sowie ein vollständiges **Windows-11-Fluent-2-Redesign**!

## Schnellstart für Tester:innen

- **Option A – Installer (empfohlen)**: Lade `Zadur-Setup-1.2.0-beta.2-win-x64.exe` herunter und folge dem deutschen Assistenten (installiert schnell und ohne Administratorrechte in deinen Benutzerordner – optional mit Desktop-Symbol und Explorer-Kontextmenü *„Mit Zadur öffnen“*).
- **Option B – Portables ZIP**: Lade `Zadur-1.2.0-beta.2-win-x64.zip` herunter, entpacke den Ordner und starte `Zadur.exe`.
- **Voraussetzungen**: Nur Windows 10 (1809+) oder Windows 11 (x64) mit Edge WebView2 (unter Windows 11 vorinstalliert). **Weder .NET 10 noch Git für Windows müssen installiert werden** – beides ist vollständig enthalten!
- *Hinweis zu Windows SmartScreen*: Da diese Beta noch nicht mit einem kostenpflichtigen Code-Signing-Zertifikat signiert ist, zeigt Windows beim ersten Start ggf. SmartScreen an → **Weitere Informationen** → **Trotzdem ausführen**.

## Neu in v1.2.0-beta.2

### 1. Integriertes MinGit & deutscher Windows-Installer
- **Zero-Dependency-Betrieb**: Offizielles `MinGit 2.56.1.2` (SHA-256-geprüft) liegt direkt neben `Zadur.exe` und wird automatisch genutzt – kein separates Git für Windows mehr erforderlich.
- **Inno Setup 6 Installer**: Benutzerbezogene Installation ohne UAC-Abfrage, saubere Deinstallation, optionales Explorer-Kontextmenü für `.crea`- und `.stet`-Buchordner.

### 2. Vollständiges Windows-11-Fluent-2-Redesign
- **`MicaAlt` & Karten-Tiefe**: Das Hauptfenster nutzt Windows 11 `MicaAlt`, die Windows-Systemakzentfarbe und ein erhabenes, abgerundetes Manuskriptblatt.
- **Integrierte Titelleiste + einzeiliger Simplified Fluent Ribbon**: `Datei`-Menü, `Sichern`, `Fassung`, `Abgleichen`, `?` Hilfe und `⚙` Einstellungen sitzen direkt in der 44-px-Titelleiste – darunter ein übersichtlicher einzeiliger Ribbon mit Ansichtsumschalter (`Schreiben`, `Wiki`, `Verlauf`, `Zeitleiste`, `Statistik`).
- **Windows-11-Startseite**: 4 Schnellstart-Karten + durchsuchbare Kachel-/Listenansicht statt Holzregal.
- **Transparenter Navigator & Rechts-Werkzeugleiste (Tool Rail)**: Aktive Szenen erhalten den typischen 3-px-Windows-Akzentstreifen; `Details`, `Verlauf`, `Notizen` und `Feedback` lassen sich über die rechte Werkzeugleiste bei Bedarf ein- und ausblenden (inkl. Zähler-Badges).
- **Schwebende Auswahl-Minisymbolleiste & interaktive Statusleiste**: Text markieren öffnet eine Word-artige Formatierleiste direkt über der Auswahl; die untere Statusleiste bietet klickbare Wort-/Ziel-Anzeigen, Sprachwechsel und einen Live-Textzoom (`− 100 % +`).
- **Integrierte Ansichten & Windows-11-Einstellungen**: Wiki, Grafischer Verlauf, Zeitleiste, Schreibstatistik, Rechtschreibung, Hilfe und neu gestaltete `SettingsCard`-Einstellungen öffnen sich direkt im Hauptfenster – und lassen sich per Klick auf *„In eigenem Fenster öffnen“* weiterhin für Zweitmonitore auskoppeln.

## Feedback erwünscht

Bei Fehlern oder Wünschen öffne bitte `? → Problembericht erstellen …` – der Bericht enthält nur technische Eckdaten (keine Buchtitel, Texte oder persönlichen Pfade).
