using Zadur.Core.Model;

namespace Zadur.Core.Books;

public static class SampleBook
{
    public const string Title = "Ein Sommer am See";

    public static async Task<Book> CreateAsync(string destinationDir)
    {
        var book = await Book.CreateAsync(destinationDir, Title, "Zadur", "de");
        var firstChapter = book.Manifest.Chapters[0];
        book.UpdateManifest(m => m.UpdateChapter(firstChapter.Id, c => c.Title = "Ankunft"));

        var arrivalId = book.Manifest.SceneIds[0];
        Write(book, arrivalId, "Am Steg",
            [new Fact("Datum", "14.7.1998"), new Fact("Uhrzeit", "10:15"), new Fact("Ort", "Steg")],
            "Der Bus hielt nur einmal am Tag am See, und Lene war die Einzige, die ausstieg. Sie stellte den Koffer auf den Steg und sah zum Seehaus hinüber. Die Fensterläden waren geschlossen, wie damals.\n\n" +
            "Im Schilf rief ein Vogel.{>>Vielleicht noch ein Geräusch vom Wasser? Es ist sehr still hier.<<} Lene kannte den Ruf, aber nicht den Namen.\n");

        var past = book.AddScene(firstChapter.Id, arrivalId);
        Write(book, past.Id, "Damals",
            [new Fact("Datum", "Sommer 1978"), new Fact("Ort", "[[Seehaus]]")],
            "Der Vater hatte das Boot jedes Frühjahr selbst gestrichen, jedes Mal in einer anderen Farbe. In dem Sommer, in dem Lene sieben wurde, war es gelb, und sie durfte zum ersten Mal allein hinausrudern. Auf die Ruderbank hatte er mit Bleistift geschrieben:\n\n" +
            "> Für Lene, die *Kapitänin*. Vor dem Gewitter bist du zurück.\n");

        var storm = book.AddChapter("Gewitter", firstChapter.Id);
        var warningId = storm.SceneIds[0];
        Write(book, warningId, "Die Warnung",
            [new Fact("Datum", "14.7.1998"), new Fact("Uhrzeit", "16:00"), new Fact("Ort", "Steg")],
            "Am Nachmittag kam der Fischer vorbei und zeigte zum Himmel. »Heute Nacht wird es laut«, sagte er. »Schließ die Läden.«\n\n" +
            "Lene lachte, aber am Abend zog sie die Läden trotzdem zu.{>>TODO: Einen Namen für den Fischer finden.<<}\n");

        var night = book.AddScene(storm.Id, warningId);
        Write(book, night.Id, "Nacht im Seehaus",
            [new Fact("Datum", "14.7.1998"), new Fact("Uhrzeit", "23:30"), new Fact("Ort", "[[Seehaus]]")],
            "Der Donner kam über das Wasser wie ein schwerer Wagen. Lene saß im Dunkeln und zählte die Sekunden zwischen Blitz und Knall, so wie es ihr der Vater beigebracht hatte.\n\n" +
            "Bei drei hörte sie auf zu zählen. Jemand klopfte an die Tür.\n");

        var lene = book.Wiki.Create("Lene", WikiKind.Character);
        lene.Facts = [new Fact("Alter", "34"), new Fact("Beruf", "Fotografin"), new Fact("Zuhause", "[[Seehaus]]")];
        lene.Body = "Kommt nach zwanzig Jahren zurück an den See. Fotografiert lieber, als dass sie redet.\n";
        book.Wiki.Save(lene);

        var house = book.Wiki.Create("Seehaus", WikiKind.Place);
        house.Facts = [new Fact("Lage", "Ostufer, am Ende des Stegs")];
        house.Body = "Das Ferienhaus der Familie. Seit dem Tod des Vaters steht es leer.\n";
        book.Wiki.Save(house);

        await book.SaveVersionAsync(activeMinutes: 25, customSubject: "Erste Fassung aller Szenen");

        var scene = book.ReadScene(arrivalId);
        scene.Body += "\nSie nahm den Schlüssel aus der Jackentasche. Er war kleiner, als sie ihn in Erinnerung hatte.\n";
        book.WriteScene(scene);
        await book.SaveVersionAsync(activeMinutes: 8);
        await book.SetMilestoneAsync("Erste Fassung", "Zum Ausprobieren: Diese Markierung steht im Verlauf.");

        var main = await book.CurrentBranchAsync();
        await book.StartExperimentAsync("Anderes Ende", carryChanges: false);
        var ending = book.ReadScene(night.Id);
        ending.Body = ending.Body.Replace("Jemand klopfte an die Tür.", "Das Gewitter zog weiter, und mit ihm die Angst.", StringComparison.Ordinal);
        book.WriteScene(ending);
        await book.SaveVersionAsync(activeMinutes: 6);
        await book.SwitchToAsync(main);

        return new Book(destinationDir);
    }

    private static void Write(Book book, string id, string title, List<Fact> facts, string body)
    {
        var scene = book.ReadScene(id);
        scene.Title = title;
        scene.FactList = facts;
        scene.Body = body;
        book.WriteScene(scene);
    }
}
