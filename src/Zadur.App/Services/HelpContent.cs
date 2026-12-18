namespace Zadur.App.Services;

public sealed record HelpTopic(string Id, string Title, string Body, bool Monospace = false);

public static class HelpContent
{
    public static readonly IReadOnlyList<HelpTopic> Topics =
    [
        new("start", "Erste Schritte",
            "Zadur ist ein Schreibprogramm für lange Texte mit vollständigem, verzweigbarem Verlauf. " +
            "Im Hintergrund arbeitet Git – du siehst davon aber nichts.\n\n" +
            "• Ein Buch ist ein .crea-Ordner (ältere .stet-Bücher öffnen sich genauso und können umbenannt werden).\n" +
            "• Alle Dateien liegen als offenes Markdown + YAML vor: lesbar mit jedem Texteditor.\n" +
            "• Beim Tippen speichert Zadur automatisch nach kurzer Pause auf die Festplatte. Mit Strg+S sicherst du eine bewusste Version im Verlauf.\n" +
            "• Links findest du den Navigator (Teile, Kapitel, Szenen, Buchseiten), rechts den Inspektor (Details, Verlauf, Notizen, Feedback).\n\n" +
            "Tipp: Über „Beispielbuch ansehen“ erstellt Zadur „Ein Sommer am See“ mit Rückblende, Kommentaren, Wiki, Meilenstein und einem Experiment zum Ausprobieren."),

        new("versions", "Versionen und Verlauf",
            "Nichts geht verloren.\n\n" +
            "• Automatisches Sichern: Beim Tippen schreibt Zadur deine Änderungen nach ca. 1,5 Sekunden auf die Festplatte.\n" +
            "• Version sichern (Strg+S): Legt eine dauerhafte Version im Verlauf an. Im kleinen Hinweis oben kannst du optional eine Notiz zur Version ergänzen.\n" +
            "• Schnappschüsse: Alle 10 Minuten, beim Schließen des Buchs und vor großen Änderungen legt Zadur automatisch einen Sicherheits-Schnappschuss an.\n" +
            "• Szenen-Verlauf (Inspektor → Verlauf): Klicke auf einen beliebigen Stand, um die wortgenaue Differenz (grün = neu, rot durchgestrichen = entfernt) zu sehen und den Stand mit einem Klick wiederherzustellen (mit Strg+Z rückgängig machbar).\n" +
            "• Grafischer Verlauf (Strg+Alt+Y): Zeigt alle Fassungen, Experimente, Meilensteine und Exporte in übersichtlichen Spuren."),

        new("experiments", "Experimente und Meilensteine",
            "Du willst ein Kapitel aus einer anderen Perspektive ausprobieren oder ein alternatives Ende schreiben?\n\n" +
            "• Neues Experiment (Strg+Umschalt+E): Startet eine eigene Fassung. Was du dort schreibst, ändert deine Hauptfassung nicht.\n" +
            "• Wechseln: Über das Fassungs-Menü oben links wechselst du jederzeit zwischen Hauptfassung und Experimenten. Offene Änderungen werden zuvor automatisch gesichert.\n" +
            "• Übernehmen: Übernimm entweder das ganze Experiment oder nur einzelne Szenen in die Hauptfassung. Wenn sich dieselbe Textstelle auf beiden Seiten geändert hat, zeigt Zadur beide Varianten nebeneinander (Hauptfassung | Experiment) – ganz ohne Konfliktmarkierungen.\n" +
            "• Ablegen: Experimente werden nie gelöscht, sondern nur abgelegt und lassen sich jederzeit wieder zurückholen.\n" +
            "• Meilenstein setzen (Strg+Umschalt+M): Markiert wichtige Stände (z. B. „Erste Fassung“, „Vor Lektorat“) im Verlauf."),

        new("comments", "Kommentare, TODOs und Feedback",
            "Kommentare und TODOs stehen direkt im Text (CriticMarkup), damit sie bei Umstellungen nie verrutschen – im Export werden sie automatisch ausgeblendet (oder auf Wunsch als echte Word-Kommentare mitgenommen).\n\n" +
            "• Kommentar einfügen: Strg+Alt+M (auf einer Auswahl oder an der Schreibmarke).\n" +
            "• TODO einfügen: Strg+Alt+T.\n" +
            "• Kommentare ein-/ausblenden: Strg+Umschalt+K.\n" +
            "• Notizen-Übersicht (Inspektor → Notizen): Alle Kommentare und TODOs des gesamten Buchs, filterbar, mit Sprung zur Stelle und „Erledigt“.\n" +
            "• Kommentare von anderen: Wenn du im Buch einer anderen Person kommentierst, setzt Zadur automatisch „@Name:“ voran. Schreibst du unter Pseudonym, markiere das Buch über „Ja, es ist mein Buch“.\n" +
            "• Feedback-Postfach (Inspektor → Feedback): Sammle Rückmeldungen, Fotos/Anhänge und importiere Word-Kommentare direkt aus zurückgegebenen .docx-Dateien – ganz ohne Word oder Pandoc – und platziere sie an der passenden Stelle im Manuskript."),

        new("wiki", "Wiki, Fakten und Zeitleiste",
            "Das Wiki liegt im Ordner wiki/ deines Buchs und reist mit jedem Backup, Experiment und Server-Abgleich mit.\n\n" +
            "• Wiki öffnen: Strg+Alt+W. Einträge sind nach Figur, Ort, Begriff und Notiz gruppiert.\n" +
            "• Automatische Erkennung: Alle Titel und „Andere Namen“ werden im Text dezent gepunktet unterstrichen (auch mit deutschem Genitiv wie „Maras“ oder „Hansens“). Im Manuskript steht keinerlei Spezial-Markup.\n" +
            "• Fakten-Karte & Strg-Klick: Fahre mit der Maus über einen Namen für eine Kurzinfo; Strg-Klick öffnet den Eintrag.\n" +
            "• Nicht gemeint: Schließt verwechselbare Formen aus (z. B. „Andreas“ bei einem Eintrag für „Andrea“).\n" +
            "• Fakten-Vererbung: Fakten an Teilen und Kapiteln vererben sich an die enthaltenen Szenen.\n" +
            "• Zeitleiste (Strg+Alt+L): Liest „Datum“ und „Uhrzeit“ jeder Szene (z. B. „14.7.1998“, „Sommer 1978“, „23:30“) und hebt Rückblenden im Diagramm hervor."),

        new("spelling", "Rechtschreibung",
            "Zadur prüft deine Szenen mit dem eingebauten Windows-Wörterbuch in der Sprache deines Buchs – ohne ungefragte Autokorrektur.\n\n" +
            "• Wiki-Namen (samt Genitiv-Formen) und die Wörterliste des Buchs gelten automatisch als richtig, ohne das Windows-Wörterbuch zu verschmutzen.\n" +
            "• Rechtsklick auf ein rot gewellt markiertes Wort zeigt bis zu 5 Vorschläge, „Für dieses Buch erlauben“ und „Ignorieren“.\n" +
            "• Apostroph-Hinweis (deutsche Bücher): Ein englisches Genitiv-s an bekannten Namen (z. B. „Gabriela's“) wird blau gepunktet markiert mit Korrekturvorschlag („Gabrielas“).\n" +
            "• Rechtschreibung im ganzen Buch prüfen (Strg+Umschalt+R): Zeigt alle unbekannten Wörter sortiert nach Häufigkeit, mit „Überall ersetzen“ und Fundstellen."),

        new("export", "Exportieren",
            "Mit Strg+E exportierst du dein Buch in sechs Formate:\n\n" +
            "• PDF – Manuskript: A4, Times 12 pt, großer Zeilenabstand, Kopfzeile und Fassungs-Fußzeile auf jeder Seite.\n" +
            "• PDF – Buch: 13,5 × 21 cm Buchsatz, Blocksatz mit Silbentrennung, Kolumnentitel, Kapitel auf rechten Seiten, Titelei, Impressum, Widmung & Motto.\n" +
            "• ePUB: E-Book mit Inhaltsverzeichnis, Titelbild, deinem Stylesheet und Kolophon.\n" +
            "• Word (.docx) & OpenDocument (.odt): Mit sauberen Absatzvorlagen; optional werden Kommentare/TODOs als echte Word-Kommentare übernommen.\n" +
            "• Markdown: Das zusammengeführte Manuskript in einer Datei.\n\n" +
            "Vor jedem Export sichert Zadur offene Änderungen als Version und setzt eine Export-Markierung im Verlauf. Pandoc und Typst lädt Zadur bei Bedarf geprüft aus den offiziellen Windows-Releases herunter."),

        new("backups", "Backups",
            "Ein Backup packt dein ganzes Buch (samt Verlauf, Experimenten, Feedback und Anhängen) in eine einzige .crea.zip-Datei.\n\n" +
            "• Manuelles Backup: Strg+Alt+B.\n" +
            "• Automatische Backups: Pro Buch und PC einstellbar (standardmäßig täglich in Dokumente\\Zadur-Backups, ältere werden automatisch rotiert).\n" +
            "• Sicher für Cloud-Ordner: Im Gegensatz zum offenen Buch-Ordner darf eine .crea.zip-Datei problemlos in OneDrive, Dropbox oder Nextcloud liegen.\n" +
            "• Wiederherstellen: Datei → Backup wiederherstellen prüft das Archiv auf Vollständigkeit und Sicherheit, ohne bestehende Bücher zu überschreiben."),

        new("server", "Server und mehrere PCs",
            "Wenn du an mehreren Computern schreibst (Windows, Mac oder iPad/iPhone), hält ein Git-Server (z. B. Gitea, Forgejo, GitHub oder ein eigener SSH-Server) deine Bücher synchron.\n\n" +
            "• Warum kein OneDrive/Dropbox für das offene Buch? Datei-Synchronisation kann einen .git-Ordner beschädigen. Zadur warnt dich, wenn ein Buch in einem Cloud-Ordner liegt, und hilft beim Verschieben.\n" +
            "• Anmeldung: Per SSH-Schlüssel (inkl. eigenem Deploy-Schlüssel nur für dieses Buch) oder Benutzername & Passwort/Token – sicher gespeichert in der Windows-Anmeldeinformationsverwaltung, niemals in der Buchdatei.\n" +
            "• Abgleichen (Strg+Alt+S): Beim Öffnen holt Zadur neue Stände; nach Strg+S sendet Zadur im Hintergrund, ohne dir in den laufenden Text zu schreiben."),

        new("proofs", "Signatur und Nachweise",
            "Für Schreibgruppen, Verlage oder Urheberrechts-Nachweise kannst du belegen, wann ein Text exakt in dieser Form vorlag.\n\n" +
            "• Signaturen (Einstellungen → Signatur & Zeitstempel): Zadur-Schlüssel (Ed25519), Windows SSH-Agent, S/MIME oder OpenPGP (Gpg4win). Schlägt eine Signatur fehl, sichert Zadur trotzdem unsigniert – keine Version geht verloren.\n" +
            "• Vertrauenswürdige Zeitstempel (RFC 3161): Kostenlos über DigiCert und Sectigo. Die Dienste erhalten nur eine SHA-256-Prüfsumme, niemals Text.\n" +
            "• Nachweis-Ordner: Enthält alle Buchdateien (bzw. die exportierte Datei), Beleg.txt, Zeitstempel (.tsr), Zertifikate (.pem), Signatur und eine verständliche LIESMICH.txt mit Prüf-Befehlen für Windows PowerShell und OpenSSL.\n" +
            "• Datei prüfen: Überprüft jede beliebige exportierte Datei gegen die gespeicherten Zeitstempel des Buchs."),

        new("stats", "Statistik",
            "Mit Strg+Alt+I (oder Klick auf „Heute“ in der Statusleiste) öffnest du die Schreibstatistik:\n\n" +
            "• Kacheln für Heute, Diese Woche, Schreib-Serie (ein noch leerer heutiger Tag unterbricht die Serie nicht) und das gesamte Buch.\n" +
            "• Balkendiagramm für 30 Tage, 12 Wochen oder die gesamte Geschichte (inkl. Tabellenansicht).\n" +
            "• Wachstumsverlauf des Buchs sowie Wortzahlen und Fertigstellungsgrad pro Kapitel.\n" +
            "• Eigenes Tagesziel (pro PC) und Buchziel (reist mit dem Buch)."),

        new("shortcuts", "Tastenkürzel",
            "DATEI\n" +
            "  Strg+Umschalt+N      Neues Buch\n" +
            "  Strg+O               Buch öffnen\n" +
            "  Strg+S               Version sichern\n" +
            "  Strg+Umschalt+S      Sichern unter …\n" +
            "  Strg+E               Exportieren …\n" +
            "  Strg+Alt+B           Backup sichern …\n\n" +
            "BEARBEITEN & SUCHEN\n" +
            "  Strg+Z / Strg+Y      Rückgängig / Wiederholen\n" +
            "  Strg+F               Im ganzen Buch suchen\n" +
            "  Strg+H               Suchen und ersetzen\n" +
            "  F3 / Umschalt+F3     Nächster / Vorheriger Treffer\n" +
            "  Esc                  Suchleiste / Vergleich schließen\n\n" +
            "FORMAT\n" +
            "  Strg+I               Kursiv (*…*)\n" +
            "  Strg+B               Fett (**…**)\n" +
            "  Strg+Alt+M           Kommentar einfügen\n" +
            "  Strg+Alt+T           TODO einfügen\n\n" +
            "BUCH & FASSUNG\n" +
            "  Strg+N               Neue Szene\n" +
            "  Strg+Alt+N           Neues Kapitel\n" +
            "  Strg+Alt+W           Wiki öffnen\n" +
            "  Strg+Umschalt+W      Wiki-Eintrag aus Auswahl\n" +
            "  Strg+Klick           Unterstrichenen Wiki-Namen öffnen\n" +
            "  Strg+Alt+L           Zeitleiste\n" +
            "  Strg+Alt+I           Statistik\n" +
            "  Strg+Umschalt+R      Rechtschreibung im ganzen Buch prüfen\n" +
            "  Strg+Alt+S           Mit dem Server abgleichen\n" +
            "  Strg+Umschalt+E      Neues Experiment\n" +
            "  Strg+Umschalt+M      Meilenstein setzen\n" +
            "  Strg+Alt+Y           Grafischer Verlauf\n\n" +
            "ANSICHT & HILFE\n" +
            "  Strg++ / Strg+-      Schrift größer / kleiner\n" +
            "  Strg+Umschalt+K      Kommentare zeigen/verbergen\n" +
            "  Strg+Alt+F           Fokusmodus\n" +
            "  F1                   Zadur-Hilfe",
            Monospace: true),

        new("trouble", "Wenn etwas nicht klappt",
            "• Git fehlt: Zadur braucht Git für Windows (https://git-scm.com/download/win). Danach Zadur neu starten.\n" +
            "• Buch in OneDrive / Dropbox beschädigt: Wenn ein Server eingerichtet ist, hole das Buch frisch über „Buch vom Server holen“ oder stelle das letzte automatische Backup wieder her.\n" +
            "• Problem melden: Über Hilfe → Problem melden erstellt Zadur eine rein technische Zusammenfassung (Windows-Version, Werkzeuge, Buch-Zahlen, letzte Meldungen) – niemals Text aus deinem Buch.")
    ];
}
