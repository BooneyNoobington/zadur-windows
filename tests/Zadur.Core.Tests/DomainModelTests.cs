using System.Text;
using Xunit;
using Zadur.Core.Model;

namespace Zadur.Core.Tests;

public sealed class DomainModelTests
{
    [Fact]
    public void Manifest_RoundTrips_UnknownKeys_And_SinglePlacement()
    {
        var yaml = """
            format: 1
            title: "Der Leuchtturm"
            authors:
              - "Jane Doe"
            language: de
            quotes: guillemets
            year: 2026
            license: "CC-BY-SA-4.0"
            rights: "© 2026 Jane Doe"
            wordGoal: 80000
            words:
              - "Ärger"
              - "Anker"
            front:
              - page: dedication
                scene: d11111
              - page: foreword
                scene: s11111
            structure:
              - chapter: "Ankunft"
                id: c11111
                facts:
                  "Datum": "1953-03-14"
                scenes:
                  - s11111
            back:
              - page: afterword
                scene: b11111
              - page: page
                scene: d11111
            otherAppKey:
              nested: 42
            """;

        var parsed = Manifest.Parse(yaml);
        Assert.Equal("Der Leuchtturm", parsed.Title);
        Assert.Equal(["Jane Doe"], parsed.Authors);
        Assert.Equal(QuoteStyle.Guillemets, parsed.Quotes);
        Assert.Equal(80000, parsed.Goal);
        // Single-placement invariant: s11111 is in story so removed from front; d11111 is in front so removed from back
        Assert.Single(parsed.Front);
        Assert.Equal("d11111", parsed.Front[0].SceneId);
        Assert.Single(parsed.Back);
        Assert.Equal("b11111", parsed.Back[0].SceneId);
        Assert.Single(parsed.Unknown);
        Assert.Equal("otherAppKey", parsed.Unknown[0].Key);

        var reserialized = parsed.ToYaml();
        Assert.DoesNotContain("\r\n", reserialized);
        var reparsed = Manifest.Parse(reserialized);
        Assert.Equal(parsed, reparsed);
        Assert.Contains("otherAppKey:", reserialized);
    }

    [Fact]
    public void Manifest_SortedWords_UsesGermanCollation()
    {
        var sorted = Manifest.SortedWords(["Öl", "Anker", "Ärger", "Brot", "Anker"]);
        Assert.Equal(["Anker", "Ärger", "Brot", "Öl"], sorted);
    }

    [Fact]
    public void SceneFile_PreservesRawHeader_UntilMetadataChanges()
    {
        var raw = "---\ntitle:  \"Die Ankunft\"\ncustomKey: keep-me\n---\nDer Wind kam von Westen.\n";
        var scene = SceneFile.Parse("s1", raw);
        Assert.Equal("Die Ankunft", scene.Title);
        Assert.Equal("Der Wind kam von Westen.\n", scene.Body);

        // Body edit must NOT disturb raw header bytes
        scene.Body = "Neue Prosa.\n";
        Assert.Equal("---\ntitle:  \"Die Ankunft\"\ncustomKey: keep-me\n---\nNeue Prosa.\n", scene.Serialized());

        // Metadata edit re-emits YAML while preserving customKey
        scene.Status = SceneStatus.Revised;
        var outText = scene.Serialized();
        Assert.Contains("customKey: keep-me", outText);
        Assert.Contains("status: revised", outText);
        Assert.EndsWith("Neue Prosa.\n", outText);
    }

    [Fact]
    public void Typography_SmartQuotes_Idempotent_And_HandlesEmphasisAndApostrophes()
    {
        var input = """
            *"Ja"*, sagte er. "*Gut*, 'n Abend!"
            Wie geht's Andreas' Boot?
            Er fragte: "Sagte sie 'Hallo'?"
            """;

        var guillemets = Typography.Quotes(input, QuoteStyle.Guillemets);
        Assert.Contains("*»Ja«*", guillemets);
        Assert.Contains("»*Gut*, ’n Abend!«", guillemets);
        Assert.Contains("Wie geht’s Andreas’ Boot?", guillemets);
        Assert.Contains("»Sagte sie ›Hallo‹?«", guillemets);

        // Idempotency
        Assert.Equal(guillemets, Typography.Quotes(guillemets, QuoteStyle.Guillemets));
        Assert.Equal(0, Typography.Changes(guillemets, Typography.Quotes(guillemets, QuoteStyle.Guillemets)));

        // Dashes and ellipses
        Assert.Equal("Wort – Wort… {--nicht--}", Typography.DashesAndEllipses("Wort -- Wort... {--nicht--}"));
    }

    [Fact]
    public void Rights_GeneratesGermanAndEnglishLicenseStatements()
    {
        var de = BookLicense.Statement("CC-BY-SA-4.0", "de");
        Assert.Contains("deed.de", de);
        Assert.Contains("CC BY-SA 4.0", de);

        var en = BookLicense.Statement("CC0-1.0", "en");
        Assert.Contains("public domain", en);
        Assert.DoesNotContain("deed.de", en);

        Assert.Equal("Alle Rechte vorbehalten.", BookLicense.Statement(null, "de"));
        Assert.Equal("Lizenz: MIT", BookLicense.Statement("MIT", "de"));
    }

    [Fact]
    public void CriticMarkup_ParsesRemovesAndPlacesCleanly()
    {
        var text = "Sie {==sah zurück==}{>>@Gisela: Zu schnell?<<} und ging.{>>TODO: Zeit prüfen<<}";
        var notes = CriticMarkup.Notes(text, "s1", "Ankunft");
        Assert.Equal(2, notes.Count);
        Assert.Equal(NoteKind.Comment, notes[0].Kind);
        Assert.Equal("Gisela", notes[0].Author);
        Assert.Equal("sah zurück", notes[0].Highlighted);
        Assert.Equal("Zu schnell?", notes[0].Text);
        Assert.Equal(NoteKind.Todo, notes[1].Kind);
        Assert.Equal("Zeit prüfen", notes[1].Text);

        var afterRemove = CriticMarkup.Removing(notes[0], text);
        Assert.Equal("Sie sah zurück und ging.{>>TODO: Zeit prüfen<<}", afterRemove);

        Assert.Null(CriticMarkup.CommentAuthor("Paul", ["Paul Weber"]));
        Assert.Equal("Gisela", CriticMarkup.CommentAuthor("Gisela", ["Paul Weber"]));
    }

    [Fact]
    public void WikiMatcher_LongestMatchBeatsShorterGenitive_AndHonorsNotMeant()
    {
        var regex = WikiMatcher.BuildRegex(["Andrea", "Andreas", "Mara", "Hans"]);
        var text = "Andreas sprach mit Maras Freundin und Hansens Bruder über Andreasstraße.";
        var matches = WikiMatcher.Matches(text, regex);
        Assert.Equal(["Andreas", "Mara", "Hans"], matches.Select(m => m.Name).ToList());
        Assert.DoesNotContain(matches, m => m.FullMatch.Contains("Andreasstraße"));

        var excluded = WikiMatcher.Matches("Andreas kam.", WikiMatcher.BuildRegex(["Andrea"]), new HashSet<string> { "Andreas" });
        Assert.Empty(excluded);
    }

    [Fact]
    public void SpellingRules_ApostropheHints_RespectGermanRulesAndAmbiguity()
    {
        var names = SpellingRules.NameParts(["Gabriela", "Andreas", "Andrea"]);
        var text = "Gabriela's Hut, Andreas's Boot und Andrea's Mantel.{>>Gabriela's im Kommentar<<}";
        var hints = SpellingRules.ApostropheHints(text, "de", names, new HashSet<string>());

        // Gabriela's -> Gabrielas; Andreas's -> Andreas'; Andrea's allowed because Andreas exists; comment skipped
        Assert.Equal(2, hints.Count);
        Assert.Equal("Gabrielas", hints[0].Suggestion);
        Assert.Equal("Andreas'", hints[1].Suggestion);
    }

    [Fact]
    public void TextSearch_HandlesNfcNfdEquivalence_AndAccentSensitivity()
    {
        var nfd = "Ba\u0308r und Bar";
        var matches = TextSearch.Ranges("bär", nfd, caseSensitive: false);
        Assert.Single(matches);
        Assert.Equal(0, matches[0].Start);
        Assert.Equal(4, matches[0].Length); // B + a + combining umlaut + r = 4 UTF-16 code units
    }

    [Fact]
    public void WordDiff_ComputesInsertedAndRemovedWords()
    {
        var segs = WordDiff.Diff("Der alte Mann ging schnell heim.", "Der junge Mann ging langsam heim.");
        var summary = WordDiff.Summarize(segs);
        Assert.Equal(2, summary.InsertedWords);
        Assert.Equal(2, summary.RemovedWords);
        Assert.Equal("Der alte Mann ging schnell heim.", string.Concat(segs.Where(s => s.Kind != WordDiff.SegmentKind.Inserted).Select(s => s.Text)));
        Assert.Equal("Der junge Mann ging langsam heim.", string.Concat(segs.Where(s => s.Kind != WordDiff.SegmentKind.Removed).Select(s => s.Text)));
    }

    [Fact]
    public void ManifestMerger_ThreeWayMerge_KeepsBothAdditions_AndRemovalBeatsMove()
    {
        var baseM = new Manifest
        {
            Title = "Buch",
            Structure = [StructureNode.FromChapter(new Chapter("c1", "Eins", ["s1", "s2", "s3"]))]
        };
        var ours = baseM.DeepClone();
        ours.Chapters[0].SceneIds.Remove("s2"); // removed in ours
        ours.Chapters[0].SceneIds.Add("s4");    // added in ours

        var theirs = baseM.DeepClone();
        theirs.Chapters[0].SceneIds = ["s2", "s1", "s3", "s5"]; // moved s2, added s5 after s3

        var merged = ManifestMerger.Merge(baseM, ours, theirs);
        // Removal beats move (s2 gone); both s4 and s5 kept
        Assert.Equal(["s1", "s3", "s5", "s4"], merged.Chapters[0].SceneIds);
    }

    [Fact]
    public void ConflictSegment_ParsesTwoWayAndDiff3()
    {
        var text = """
            Davor
            <<<<<<< Hauptfassung
            Zeile A
            ||||||| Ursprung
            Alt
            =======
            Zeile B
            >>>>>>> Experiment
            Danach
            """;

        var segs = ConflictSegment.Parse(text);
        Assert.NotNull(segs);
        Assert.Equal(3, segs!.Count);
        var conflict = Assert.IsType<ConflictSegment.Conflict>(segs[1]);
        Assert.Equal("Zeile A\n", conflict.Main);
        Assert.Equal("Zeile B\n", conflict.Experiment);
    }

    [Fact]
    public void Timeline_ParsesGermanDatesSeasonsTimes_AndMarksFlashbacks()
    {
        var manifest = new Manifest
        {
            Title = "Test",
            Structure = [StructureNode.FromChapter(new Chapter("c1", "Ankunft", ["s1", "s2", "s3"]))]
        };
        var scenes = new Dictionary<string, SceneFile>
        {
            ["s1"] = new("s1", "Text", "Am Steg", facts: [new("Datum", "14.7.1998"), new("Uhrzeit", "10:15")]),
            ["s2"] = new("s2", "Text", "Damals", facts: [new("Datum", "Sommer 1978"), new("Ort", "[[Seehaus]]")]),
            ["s3"] = new("s3", "Text", "Nacht", facts: [new("Datum", "14. Juli 1998"), new("Uhrzeit", "23:30")]),
        };

        var timeline = TimelineBuilder.Build(manifest, id => scenes[id]);
        Assert.False(timeline[0].IsFlashback);
        Assert.True(timeline[1].IsFlashback);
        Assert.Equal("Seehaus", timeline[1].Place);
        Assert.False(timeline[2].IsFlashback);
        Assert.True(timeline[1].Time! < timeline[0].Time!);
        Assert.True(timeline[0].Time! < timeline[2].Time!);
    }

    [Fact]
    public void PassageFinder_FindsNormalizedQuoteAndEmphasisMatches()
    {
        var prose = "Er sagte: »Das ist *wirklich* wichtig -- sehr wichtig...«{>>Kommentar<<} am Steg.";
        var range = PassageFinder.FindIn("\"Das ist wirklich wichtig – sehr wichtig…\"", prose);
        Assert.NotNull(range);
        Assert.Equal("»Das ist *wirklich* wichtig -- sehr wichtig...«", prose.Substring(range!.Value.Start, range.Value.Length));
    }

    [Fact]
    public void WordDocument_ExtractsCommentsFromUpstreamFixtureDocx()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Rueckgabe.docx");
        Assert.True(File.Exists(fixture), $"Fixture missing at {fixture}");

        var comments = WordDocument.Comments(fixture);
        Assert.NotEmpty(comments);
        Assert.All(comments, c => Assert.False(string.IsNullOrWhiteSpace(c.Comment.Text)));
    }
}
