using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Zadur.Core.Model;

public sealed class ManifestException(string message) : Exception(message);

public sealed record Fact(string Key, string Value)
{
    public string DisplayValue => Value.Replace("[[", string.Empty, StringComparison.Ordinal).Replace("]]", string.Empty, StringComparison.Ordinal);

    public string? LinkedTitle =>
        Value.StartsWith("[[", StringComparison.Ordinal) &&
        Value.EndsWith("]]", StringComparison.Ordinal) &&
        Value.Length > 4
            ? Value[2..^2].Trim()
            : null;

    public static List<Fact> Setting(string key, string value, IReadOnlyList<Fact> existing)
    {
        var trimmed = value.Trim();
        var list = existing.ToList();
        var idx = list.FindIndex(f => string.Equals(f.Key, key, StringComparison.Ordinal));
        if (string.IsNullOrEmpty(trimmed))
        {
            if (idx >= 0) list.RemoveAt(idx);
        }
        else if (idx >= 0)
        {
            list[idx] = new Fact(key, trimmed);
        }
        else
        {
            list.Add(new Fact(key, trimmed));
        }
        return list;
    }
}

public enum PageKind
{
    Dedication,
    Epigraph,
    Foreword,
    Afterword,
    Acknowledgements,
    Page
}

public static class PageKindExtensions
{
    public static string ToYamlValue(this PageKind kind) => kind switch
    {
        PageKind.Dedication => "dedication",
        PageKind.Epigraph => "epigraph",
        PageKind.Foreword => "foreword",
        PageKind.Afterword => "afterword",
        PageKind.Acknowledgements => "acknowledgements",
        _ => "page"
    };

    public static PageKind ParsePageKind(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "dedication" => PageKind.Dedication,
        "epigraph" => PageKind.Epigraph,
        "foreword" => PageKind.Foreword,
        "afterword" => PageKind.Afterword,
        "acknowledgements" or "acknowledgments" => PageKind.Acknowledgements,
        _ => PageKind.Page
    };

    public static string Label(this PageKind kind) => kind switch
    {
        PageKind.Dedication => "Widmung",
        PageKind.Epigraph => "Motto",
        PageKind.Foreword => "Vorwort",
        PageKind.Afterword => "Nachwort",
        PageKind.Acknowledgements => "Danksagung",
        _ => "Weitere Seite"
    };

    public static string Title(this PageKind kind, string language)
    {
        var isEn = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        return kind switch
        {
            PageKind.Dedication => isEn ? "Dedication" : "Widmung",
            PageKind.Epigraph => isEn ? "Epigraph" : "Motto",
            PageKind.Foreword => isEn ? "Foreword" : "Vorwort",
            PageKind.Afterword => isEn ? "Afterword" : "Nachwort",
            PageKind.Acknowledgements => isEn ? "Acknowledgements" : "Danksagung",
            _ => isEn ? "Page" : "Seite"
        };
    }

    public static string Explanation(this PageKind kind) => kind switch
    {
        PageKind.Dedication => "Steht auf einer eigenen rechten Seite am Buchanfang, ohne Überschrift.",
        PageKind.Epigraph => "Ein vorangestelltes Zitat auf eigener Seite, ohne Überschrift.",
        PageKind.Foreword => "Vorwort vor dem ersten Kapitel, mit eigener Überschrift.",
        PageKind.Afterword => "Nachwort nach dem letzten Kapitel, mit eigener Überschrift.",
        PageKind.Acknowledgements => "Danksagung am Buchende, mit eigener Überschrift.",
        _ => "Eigene Buchseite vor oder nach der Geschichte."
    };

    public static bool HasHeading(this PageKind kind) => kind is not (PageKind.Dedication or PageKind.Epigraph);

    public static bool BelongsInFront(this PageKind kind) => kind is PageKind.Dedication or PageKind.Epigraph or PageKind.Foreword;

    public static string? EpubType(this PageKind kind) => kind switch
    {
        PageKind.Dedication => "dedication",
        PageKind.Epigraph => "epigraph",
        PageKind.Foreword => "foreword",
        PageKind.Afterword => "afterword",
        PageKind.Acknowledgements => "acknowledgments",
        _ => null
    };
}

public sealed record BookPage(string Kind, string SceneId)
{
    public BookPage(PageKind kind, string sceneId) : this(kind.ToYamlValue(), sceneId) { }

    public PageKind PageKind => PageKindExtensions.ParsePageKind(Kind);
}

public sealed class Chapter : IEquatable<Chapter>
{
    public string Id { get; set; }
    public string Title { get; set; }
    public List<string> SceneIds { get; set; }
    public List<Fact> Facts { get; set; }

    public Chapter(string id, string title, List<string> sceneIds, List<Fact>? facts = null)
    {
        Id = id;
        Title = title;
        SceneIds = sceneIds;
        Facts = facts ?? [];
    }

    public Chapter DeepClone() => new(Id, Title, [.. SceneIds], [.. Facts]);

    public bool Equals(Chapter? other)
    {
        if (other is null) return false;
        return Id == other.Id &&
               Title == other.Title &&
               SceneIds.SequenceEqual(other.SceneIds) &&
               Facts.SequenceEqual(other.Facts);
    }

    public override bool Equals(object? obj) => Equals(obj as Chapter);
    public override int GetHashCode() => HashCode.Combine(Id, Title, SceneIds.Count, Facts.Count);
}

public sealed class Part : IEquatable<Part>
{
    public string Id { get; set; }
    public string Title { get; set; }
    public List<Chapter> Chapters { get; set; }
    public List<Fact> Facts { get; set; }

    public Part(string id, string title, List<Chapter> chapters, List<Fact>? facts = null)
    {
        Id = id;
        Title = title;
        Chapters = chapters;
        Facts = facts ?? [];
    }

    public Part DeepClone() => new(Id, Title, Chapters.Select(c => c.DeepClone()).ToList(), [.. Facts]);

    public bool Equals(Part? other)
    {
        if (other is null) return false;
        return Id == other.Id &&
               Title == other.Title &&
               Chapters.SequenceEqual(other.Chapters) &&
               Facts.SequenceEqual(other.Facts);
    }

    public override bool Equals(object? obj) => Equals(obj as Part);
    public override int GetHashCode() => HashCode.Combine(Id, Title, Chapters.Count, Facts.Count);
}

public sealed record StructureNode(Chapter? Chapter, Part? Part)
{
    public static StructureNode FromChapter(Chapter chapter) => new(chapter, null);
    public static StructureNode FromPart(Part part) => new(null, part);

    public bool IsPart => Part is not null;
    public bool IsChapter => Chapter is not null;
    public string Id => Part?.Id ?? Chapter!.Id;
    public string Title => Part?.Title ?? Chapter!.Title;

    public StructureNode DeepClone() =>
        Part is not null ? FromPart(Part.DeepClone()) : FromChapter(Chapter!.DeepClone());
}

public sealed class Manifest : IEquatable<Manifest>
{
    public const string FileName = "manuscript.yaml";
    public const int CurrentFormat = 1;
    public const string Gitignore = ".local/\n";

    public static readonly IReadOnlyList<string> DefaultFactFields = ["Datum", "Uhrzeit", "Ort", "Perspektive"];

    private static readonly HashSet<string> KnownKeys = new(StringComparer.Ordinal)
    {
        "format", "title", "authors", "author", "language", "quotes", "year",
        "license", "rights", "cover", "epubCSS", "factFields", "words", "wordGoal",
        "front", "structure", "back"
    };

    public int Format { get; set; } = CurrentFormat;
    public string Title { get; set; } = string.Empty;
    public List<string> Authors { get; set; } = [];
    public string Language { get; set; } = "de";
    public QuoteStyle? Quotes { get; set; }
    public int? Year { get; set; }
    public string? License { get; set; }
    public string? Rights { get; set; }
    public string? Cover { get; set; }
    public string? EpubCss { get; set; }
    public List<string>? FactFields { get; set; }
    public List<string>? Words { get; set; }
    public int? WordGoal { get; set; }
    public List<BookPage> Front { get; set; } = [];
    public List<StructureNode> Structure { get; set; } = [];
    public List<BookPage> Back { get; set; } = [];
    public List<UnknownYamlKey> Unknown { get; set; } = [];

    public QuoteStyle EffectiveQuoteStyle => Quotes ?? QuoteStyleExtensions.StandardForLanguage(Language);

    public IReadOnlyList<string> SceneFactFields => FactFields is { Count: > 0 } ? FactFields : DefaultFactFields;

    public int? Goal
    {
        get => WordGoal is > 0 ? WordGoal : null;
        set => WordGoal = value is > 0 ? value : null;
    }

    public List<Chapter> Chapters
    {
        get
        {
            var result = new List<Chapter>();
            foreach (var node in Structure)
            {
                if (node.Chapter is not null)
                    result.Add(node.Chapter);
                else if (node.Part is not null)
                    result.AddRange(node.Part.Chapters);
            }
            return result;
        }
    }

    public List<string> SceneIds => Chapters.SelectMany(c => c.SceneIds).ToList();

    public List<string> PageSceneIds => Front.Select(p => p.SceneId).Concat(Back.Select(p => p.SceneId)).ToList();

    public List<string> TextIds => Front.Select(p => p.SceneId).Concat(SceneIds).Concat(Back.Select(p => p.SceneId)).ToList();

    public bool HasText(string sceneId) => TextIds.Contains(sceneId);

    public BookPage? Page(string sceneId) =>
        Front.FirstOrDefault(p => p.SceneId == sceneId) ?? Back.FirstOrDefault(p => p.SceneId == sceneId);

    public HashSet<string> AllIds()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in Front) ids.Add(p.SceneId);
        foreach (var p in Back) ids.Add(p.SceneId);
        foreach (var node in Structure)
        {
            if (node.Chapter is not null)
            {
                ids.Add(node.Chapter.Id);
                foreach (var s in node.Chapter.SceneIds) ids.Add(s);
            }
            else if (node.Part is not null)
            {
                ids.Add(node.Part.Id);
                foreach (var c in node.Part.Chapters)
                {
                    ids.Add(c.Id);
                    foreach (var s in c.SceneIds) ids.Add(s);
                }
            }
        }
        return ids;
    }

    public Chapter? ChapterContaining(string sceneId) =>
        Chapters.FirstOrDefault(c => c.SceneIds.Contains(sceneId));

    public Chapter? ChapterWithId(string chapterId) =>
        Chapters.FirstOrDefault(c => c.Id == chapterId);

    public Part? PartContainingChapter(string chapterId) =>
        Structure.Where(n => n.Part is not null).Select(n => n.Part!).FirstOrDefault(p => p.Chapters.Any(c => c.Id == chapterId));

    public static List<string> ParseList(string commaSeparated) =>
        commaSeparated.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

    public string RightsStatement(int fallbackYear)
    {
        if (!string.IsNullOrWhiteSpace(Rights))
            return Rights.Trim();
        var year = Year ?? fallbackYear;
        var authors = string.Join(", ", Authors.Where(a => !string.IsNullOrWhiteSpace(a)));
        return string.IsNullOrEmpty(authors) ? $"© {year}" : $"© {year} {authors}";
    }

    public string NewSceneId(IEnumerable<string>? avoiding = null)
    {
        var used = AllIds();
        if (avoiding is not null)
            foreach (var a in avoiding) used.Add(a);
        return ZadurId.Make(avoiding: used);
    }

    public string NewChapterId() => ZadurId.Make("c", AllIds());

    public string NewChapterTitle() => $"Kapitel {Chapters.Count + 1}";

    public bool UpdateChapter(string chapterId, Action<Chapter> mutate)
    {
        foreach (var node in Structure)
        {
            if (node.Chapter is not null && node.Chapter.Id == chapterId)
            {
                mutate(node.Chapter);
                return true;
            }
            if (node.Part is not null)
            {
                var ch = node.Part.Chapters.FirstOrDefault(c => c.Id == chapterId);
                if (ch is not null)
                {
                    mutate(ch);
                    return true;
                }
            }
        }
        return false;
    }

    public bool UpdatePart(string partId, Action<Part> mutate)
    {
        var part = Structure.Where(n => n.Part is not null).Select(n => n.Part!).FirstOrDefault(p => p.Id == partId);
        if (part is null) return false;
        mutate(part);
        return true;
    }

    public void InsertScene(string sceneId, string chapterId, string? afterSceneId = null)
    {
        UpdateChapter(chapterId, ch =>
        {
            if (afterSceneId is not null)
            {
                var idx = ch.SceneIds.IndexOf(afterSceneId);
                if (idx >= 0)
                {
                    ch.SceneIds.Insert(idx + 1, sceneId);
                    return;
                }
            }
            ch.SceneIds.Add(sceneId);
        });
    }

    public void RemoveScene(string sceneId)
    {
        Front.RemoveAll(p => p.SceneId == sceneId);
        Back.RemoveAll(p => p.SceneId == sceneId);
        foreach (var ch in Chapters)
            ch.SceneIds.RemoveAll(s => s == sceneId);
    }

    public void MoveScene(string sceneId, string targetChapterId, int? index = null)
    {
        RemoveScene(sceneId);
        UpdateChapter(targetChapterId, ch =>
        {
            if (index is not null && index.Value >= 0 && index.Value <= ch.SceneIds.Count)
                ch.SceneIds.Insert(index.Value, sceneId);
            else
                ch.SceneIds.Add(sceneId);
        });
    }

    public void InsertPage(BookPage page)
    {
        RemoveScene(page.SceneId);
        if (page.PageKind.BelongsInFront())
            Front.Add(page);
        else
            Back.Add(page);
    }

    public void SetPageKind(string sceneId, PageKind kind)
    {
        var frontIdx = Front.FindIndex(p => p.SceneId == sceneId);
        if (frontIdx >= 0)
        {
            Front[frontIdx] = new BookPage(kind, sceneId);
            return;
        }
        var backIdx = Back.FindIndex(p => p.SceneId == sceneId);
        if (backIdx >= 0)
        {
            Back[backIdx] = new BookPage(kind, sceneId);
        }
    }

    public void MovePage(string sceneId, int direction)
    {
        // direction < 0 moves up, direction > 0 moves down
        var fIdx = Front.FindIndex(p => p.SceneId == sceneId);
        if (fIdx >= 0)
        {
            if (direction < 0 && fIdx > 0)
            {
                (Front[fIdx - 1], Front[fIdx]) = (Front[fIdx], Front[fIdx - 1]);
            }
            else if (direction > 0)
            {
                if (fIdx < Front.Count - 1)
                {
                    (Front[fIdx + 1], Front[fIdx]) = (Front[fIdx], Front[fIdx + 1]);
                }
                else
                {
                    var item = Front[fIdx];
                    Front.RemoveAt(fIdx);
                    Back.Insert(0, item);
                }
            }
            return;
        }

        var bIdx = Back.FindIndex(p => p.SceneId == sceneId);
        if (bIdx >= 0)
        {
            if (direction < 0)
            {
                if (bIdx > 0)
                {
                    (Back[bIdx - 1], Back[bIdx]) = (Back[bIdx], Back[bIdx - 1]);
                }
                else
                {
                    var item = Back[bIdx];
                    Back.RemoveAt(bIdx);
                    Front.Add(item);
                }
            }
            else if (direction > 0 && bIdx < Back.Count - 1)
            {
                (Back[bIdx + 1], Back[bIdx]) = (Back[bIdx], Back[bIdx + 1]);
            }
        }
    }

    public void InsertChapter(Chapter chapter, string? afterChapterId = null)
    {
        if (afterChapterId is not null)
        {
            for (var i = 0; i < Structure.Count; i++)
            {
                var node = Structure[i];
                if (node.Chapter is not null && node.Chapter.Id == afterChapterId)
                {
                    Structure.Insert(i + 1, StructureNode.FromChapter(chapter));
                    return;
                }
                if (node.Part is not null)
                {
                    var idx = node.Part.Chapters.FindIndex(c => c.Id == afterChapterId);
                    if (idx >= 0)
                    {
                        node.Part.Chapters.Insert(idx + 1, chapter);
                        return;
                    }
                }
            }
        }
        Structure.Add(StructureNode.FromChapter(chapter));
    }

    public bool MoveChapter(string chapterId, int direction)
    {
        for (var i = 0; i < Structure.Count; i++)
        {
            var node = Structure[i];
            if (node.Chapter is not null && node.Chapter.Id == chapterId)
            {
                var target = i + direction;
                if (target < 0 || target >= Structure.Count) return false;
                (Structure[i], Structure[target]) = (Structure[target], Structure[i]);
                return true;
            }
            if (node.Part is not null)
            {
                var idx = node.Part.Chapters.FindIndex(c => c.Id == chapterId);
                if (idx >= 0)
                {
                    var target = idx + direction;
                    if (target < 0 || target >= node.Part.Chapters.Count) return false;
                    (node.Part.Chapters[idx], node.Part.Chapters[target]) = (node.Part.Chapters[target], node.Part.Chapters[idx]);
                    return true;
                }
            }
        }
        return false;
    }

    public bool RemoveChapter(string chapterId)
    {
        var all = Chapters;
        if (all.Count < 2)
            return false;

        var chIdx = all.FindIndex(c => c.Id == chapterId);
        if (chIdx < 0)
            return false;

        var removing = all[chIdx];
        var receiver = chIdx > 0 ? all[chIdx - 1] : all[chIdx + 1];
        receiver.SceneIds.AddRange(removing.SceneIds);

        for (var i = 0; i < Structure.Count; i++)
        {
            if (Structure[i].Chapter?.Id == chapterId)
            {
                Structure.RemoveAt(i);
                return true;
            }
            if (Structure[i].Part is not null)
            {
                var removed = Structure[i].Part!.Chapters.RemoveAll(c => c.Id == chapterId);
                if (removed > 0)
                    return true;
            }
        }
        return false;
    }

    public List<Fact> EffectiveFacts(string sceneId, IReadOnlyList<Fact> sceneFacts)
    {
        var merged = new List<Fact>();
        var chapter = ChapterContaining(sceneId);
        var part = chapter is not null ? PartContainingChapter(chapter.Id) : null;

        void Apply(IEnumerable<Fact> facts)
        {
            foreach (var f in facts)
            {
                if (string.IsNullOrWhiteSpace(f.Key) || string.IsNullOrWhiteSpace(f.Value))
                    continue;
                merged = Fact.Setting(f.Key, f.Value, merged);
            }
        }

        if (part is not null) Apply(part.Facts);
        if (chapter is not null) Apply(chapter.Facts);
        Apply(sceneFacts);
        return merged;
    }

    public string? InheritedFact(string sceneId, string key)
    {
        var chapter = ChapterContaining(sceneId);
        if (chapter is null) return null;
        var chVal = chapter.Facts.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal))?.Value;
        if (!string.IsNullOrWhiteSpace(chVal)) return chVal;
        var part = PartContainingChapter(chapter.Id);
        var partVal = part?.Facts.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal))?.Value;
        return string.IsNullOrWhiteSpace(partVal) ? null : partVal;
    }

    public bool AllowWord(string word)
    {
        var trimmed = word.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return false;
        var current = Words ?? [];
        if (current.Contains(trimmed, StringComparer.Ordinal))
            return false;
        Words = SortedWords(current.Append(trimmed));
        return true;
    }

    public void DisallowWord(string word)
    {
        if (Words is null) return;
        Words.RemoveAll(w => string.Equals(w, word, StringComparison.Ordinal));
        if (Words.Count == 0)
            Words = null;
    }

    public static List<string> SortedWords(IEnumerable<string> words)
    {
        var de = CultureInfo.GetCultureInfo("de-DE").CompareInfo;
        return words
            .Select(w => w.Trim())
            .Where(w => !string.IsNullOrEmpty(w))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(w => w, Comparer<string>.Create((a, b) =>
            {
                var c = de.Compare(a, b, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
                return c != 0 ? c : string.CompareOrdinal(a, b);
            }))
            .ToList();
    }

    public static (Manifest Manifest, SceneFile Scene, string Message) NewBook(string title, string author, string language = "de")
    {
        var sceneId = ZadurId.Make();
        var chapterId = ZadurId.Make("c", new HashSet<string> { sceneId });
        var manifest = new Manifest
        {
            Format = CurrentFormat,
            Title = title.Trim(),
            Authors = string.IsNullOrWhiteSpace(author) ? [] : ParseList(author),
            Language = string.IsNullOrWhiteSpace(language) ? "de" : language.Trim(),
            Year = DateTime.Now.Year,
            Structure = [StructureNode.FromChapter(new Chapter(chapterId, "Kapitel 1", [sceneId]))]
        };
        var scene = new SceneFile(sceneId);
        var message = $"Neues Buch „{manifest.Title}“ angelegt\n\nCrea-Words: 0\n";
        return (manifest, scene, message);
    }

    public Manifest DeepClone() => new()
    {
        Format = Format,
        Title = Title,
        Authors = [.. Authors],
        Language = Language,
        Quotes = Quotes,
        Year = Year,
        License = License,
        Rights = Rights,
        Cover = Cover,
        EpubCss = EpubCss,
        FactFields = FactFields is null ? null : [.. FactFields],
        Words = Words is null ? null : [.. Words],
        WordGoal = WordGoal,
        Front = [.. Front],
        Structure = Structure.Select(n => n.DeepClone()).ToList(),
        Back = [.. Back],
        Unknown = Unknown.Select(u => new UnknownYamlKey(u.Key, YamlHelpers.CloneNode(u.Value))).ToList()
    };

    public static Manifest Parse(string yaml)
    {
        var root = YamlHelpers.ParseMapping(yaml)
            ?? throw new ManifestException("manuscript.yaml ist kein gültiges YAML-Mapping.");

        var title = root.GetString("title")?.Trim();
        if (string.IsNullOrEmpty(title))
            throw new ManifestException("In manuscript.yaml fehlt der Titel (title).");

        var manifest = new Manifest
        {
            Format = int.TryParse(root.GetString("format"), out var fmt) ? fmt : CurrentFormat,
            Title = title,
            Language = string.IsNullOrWhiteSpace(root.GetString("language")) ? "de" : root.GetString("language")!.Trim(),
            Quotes = QuoteStyleExtensions.ParseQuoteStyle(root.GetString("quotes")),
            Year = int.TryParse(root.GetString("year"), out var yr) ? yr : null,
            License = NullIfWhiteSpace(root.GetString("license")),
            Rights = NullIfWhiteSpace(root.GetString("rights")),
            Cover = NullIfWhiteSpace(root.GetString("cover")),
            EpubCss = NullIfWhiteSpace(root.GetString("epubCSS")),
            WordGoal = int.TryParse(root.GetString("wordGoal"), out var wg) && wg > 0 ? wg : null,
        };

        // authors or legacy author (scalar or sequence)
        if (root.TryGetNode("authors", out var authorsNode) || root.TryGetNode("author", out authorsNode))
        {
            if (authorsNode is YamlScalarNode s && !string.IsNullOrWhiteSpace(s.Value))
                manifest.Authors = [s.Value.Trim()];
            else if (authorsNode is YamlSequenceNode seq)
                manifest.Authors = seq.Children.OfType<YamlScalarNode>()
                    .Select(n => n.Value?.Trim() ?? string.Empty)
                    .Where(v => !string.IsNullOrEmpty(v))
                    .ToList();
        }

        if (root.TryGetNode("factFields", out var ffNode) && ffNode is YamlSequenceNode ffSeq)
        {
            var list = ffSeq.Children.OfType<YamlScalarNode>()
                .Select(n => n.Value?.Trim() ?? string.Empty)
                .Where(v => !string.IsNullOrEmpty(v))
                .ToList();
            if (list.Count > 0) manifest.FactFields = list;
        }

        if (root.TryGetNode("words", out var wNode) && wNode is YamlSequenceNode wSeq)
        {
            var list = wSeq.Children.OfType<YamlScalarNode>()
                .Select(n => n.Value?.Trim() ?? string.Empty)
                .Where(v => !string.IsNullOrEmpty(v))
                .ToList();
            if (list.Count > 0) manifest.Words = list;
        }

        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetNode("structure", out var structNode) && structNode is YamlSequenceNode structSeq)
        {
            foreach (var item in structSeq.Children.OfType<YamlMappingNode>())
            {
                if (item.GetString("part") is { } partTitle)
                {
                    var pid = NullIfWhiteSpace(item.GetString("id")) ?? ZadurId.Make("p", usedIds);
                    usedIds.Add(pid);
                    var chapters = new List<Chapter>();
                    if (item.TryGetNode("chapters", out var chNodes) && chNodes is YamlSequenceNode chSeq)
                    {
                        foreach (var chMap in chSeq.Children.OfType<YamlMappingNode>())
                            chapters.Add(ParseChapter(chMap, usedIds));
                    }
                    manifest.Structure.Add(StructureNode.FromPart(new Part(pid, partTitle, chapters, ParseFacts(item))));
                }
                else if (item.GetString("chapter") is not null)
                {
                    manifest.Structure.Add(StructureNode.FromChapter(ParseChapter(item, usedIds)));
                }
            }
        }

        var storyScenes = new HashSet<string>(manifest.SceneIds, StringComparer.Ordinal);
        var seenFront = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetNode("front", out var frontNode) && frontNode is YamlSequenceNode frontSeq)
        {
            foreach (var p in ParsePages(frontSeq))
            {
                if (!storyScenes.Contains(p.SceneId) && seenFront.Add(p.SceneId))
                    manifest.Front.Add(p);
            }
        }

        var seenBack = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetNode("back", out var backNode) && backNode is YamlSequenceNode backSeq)
        {
            foreach (var p in ParsePages(backSeq))
            {
                if (!storyScenes.Contains(p.SceneId) && !seenFront.Contains(p.SceneId) && seenBack.Add(p.SceneId))
                    manifest.Back.Add(p);
            }
        }

        foreach (var kv in root.Children)
        {
            if (kv.Key is YamlScalarNode k && k.Value is not null && !KnownKeys.Contains(k.Value))
                manifest.Unknown.Add(new UnknownYamlKey(k.Value, YamlHelpers.CloneNode(kv.Value)));
        }

        return manifest;
    }

    private static Chapter ParseChapter(YamlMappingNode map, HashSet<string> usedIds)
    {
        var title = map.GetString("chapter") ?? "Kapitel";
        var id = NullIfWhiteSpace(map.GetString("id")) ?? ZadurId.Make("c", usedIds);
        usedIds.Add(id);
        var sceneIds = new List<string>();
        if (map.TryGetNode("scenes", out var sNode) && sNode is YamlSequenceNode sSeq)
        {
            foreach (var s in sSeq.Children.OfType<YamlScalarNode>())
            {
                if (!string.IsNullOrWhiteSpace(s.Value))
                    sceneIds.Add(s.Value.Trim());
            }
        }
        return new Chapter(id, title, sceneIds, ParseFacts(map));
    }

    private static List<Fact> ParseFacts(YamlMappingNode map)
    {
        var facts = new List<Fact>();
        if (map.TryGetNode("facts", out var fNode) && fNode is YamlMappingNode fMap)
        {
            foreach (var kv in fMap.Children)
            {
                if (kv.Key is YamlScalarNode k && kv.Value is YamlScalarNode v &&
                    !string.IsNullOrWhiteSpace(k.Value) && !string.IsNullOrWhiteSpace(v.Value))
                {
                    facts.Add(new Fact(k.Value.Trim(), v.Value.Trim()));
                }
            }
        }
        return facts;
    }

    private static List<BookPage> ParsePages(YamlSequenceNode seq)
    {
        var result = new List<BookPage>();
        foreach (var map in seq.Children.OfType<YamlMappingNode>())
        {
            var scene = NullIfWhiteSpace(map.GetString("scene"));
            if (scene is null) continue;
            var kind = NullIfWhiteSpace(map.GetString("page")) ?? "page";
            result.Add(new BookPage(kind, scene));
        }
        return result;
    }

    public string ToYaml()
    {
        var root = new YamlMappingNode();
        root.Add(YamlHelpers.Plain("format"), YamlHelpers.Plain(Format.ToString(CultureInfo.InvariantCulture)));
        root.Add(YamlHelpers.Plain("title"), YamlHelpers.Quoted(Title));

        if (Authors.Count > 0)
        {
            var seq = new YamlSequenceNode();
            foreach (var a in Authors) seq.Add(YamlHelpers.Quoted(a));
            root.Add(YamlHelpers.Plain("authors"), seq);
        }

        root.Add(YamlHelpers.Plain("language"), YamlHelpers.Plain(Language));
        if (Quotes is not null)
            root.Add(YamlHelpers.Plain("quotes"), YamlHelpers.Plain(Quotes.Value.ToYamlValue()));
        if (Year is not null)
            root.Add(YamlHelpers.Plain("year"), YamlHelpers.Plain(Year.Value.ToString(CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(License))
            root.Add(YamlHelpers.Plain("license"), YamlHelpers.Quoted(License.Trim()));
        if (!string.IsNullOrWhiteSpace(Rights))
            root.Add(YamlHelpers.Plain("rights"), YamlHelpers.LiteralOrQuoted(YamlHelpers.NormalizeLf(Rights.Trim())));
        if (!string.IsNullOrWhiteSpace(Cover))
            root.Add(YamlHelpers.Plain("cover"), YamlHelpers.Quoted(Cover.Trim()));
        if (!string.IsNullOrWhiteSpace(EpubCss))
            root.Add(YamlHelpers.Plain("epubCSS"), YamlHelpers.Quoted(EpubCss.Trim()));
        if (FactFields is { Count: > 0 })
        {
            var seq = new YamlSequenceNode();
            foreach (var f in FactFields) seq.Add(YamlHelpers.Quoted(f));
            root.Add(YamlHelpers.Plain("factFields"), seq);
        }
        if (WordGoal is > 0)
            root.Add(YamlHelpers.Plain("wordGoal"), YamlHelpers.Plain(WordGoal.Value.ToString(CultureInfo.InvariantCulture)));
        if (Words is { Count: > 0 })
        {
            var seq = new YamlSequenceNode();
            foreach (var w in Words) seq.Add(YamlHelpers.Quoted(w));
            root.Add(YamlHelpers.Plain("words"), seq);
        }

        if (Front.Count > 0)
            root.Add(YamlHelpers.Plain("front"), EmitPages(Front));

        var structSeq = new YamlSequenceNode();
        foreach (var node in Structure)
        {
            if (node.Chapter is not null)
                structSeq.Add(EmitChapter(node.Chapter));
            else if (node.Part is not null)
                structSeq.Add(EmitPart(node.Part));
        }
        root.Add(YamlHelpers.Plain("structure"), structSeq);

        if (Back.Count > 0)
            root.Add(YamlHelpers.Plain("back"), EmitPages(Back));

        foreach (var u in Unknown)
            root.Add(YamlHelpers.Plain(u.Key), YamlHelpers.CloneNode(u.Value));

        return YamlHelpers.EmitNode(root);
    }

    private static YamlSequenceNode EmitPages(List<BookPage> pages)
    {
        var seq = new YamlSequenceNode();
        foreach (var p in pages)
        {
            var map = new YamlMappingNode();
            map.Add(YamlHelpers.Plain("page"), YamlHelpers.Plain(p.Kind));
            map.Add(YamlHelpers.Plain("scene"), YamlHelpers.Plain(p.SceneId));
            seq.Add(map);
        }
        return seq;
    }

    private static YamlMappingNode EmitChapter(Chapter ch)
    {
        var map = new YamlMappingNode();
        map.Add(YamlHelpers.Plain("chapter"), YamlHelpers.Quoted(ch.Title));
        map.Add(YamlHelpers.Plain("id"), YamlHelpers.Plain(ch.Id));
        var facts = EmitFacts(ch.Facts);
        if (facts is not null)
            map.Add(YamlHelpers.Plain("facts"), facts);
        var scenes = new YamlSequenceNode();
        foreach (var s in ch.SceneIds) scenes.Add(YamlHelpers.Plain(s));
        map.Add(YamlHelpers.Plain("scenes"), scenes);
        return map;
    }

    private static YamlMappingNode EmitPart(Part part)
    {
        var map = new YamlMappingNode();
        map.Add(YamlHelpers.Plain("part"), YamlHelpers.Quoted(part.Title));
        map.Add(YamlHelpers.Plain("id"), YamlHelpers.Plain(part.Id));
        var facts = EmitFacts(part.Facts);
        if (facts is not null)
            map.Add(YamlHelpers.Plain("facts"), facts);
        var chapters = new YamlSequenceNode();
        foreach (var ch in part.Chapters) chapters.Add(EmitChapter(ch));
        map.Add(YamlHelpers.Plain("chapters"), chapters);
        return map;
    }

    private static YamlMappingNode? EmitFacts(List<Fact> facts)
    {
        var nonEmpty = facts.Where(f => !string.IsNullOrWhiteSpace(f.Key) && !string.IsNullOrWhiteSpace(f.Value)).ToList();
        if (nonEmpty.Count == 0) return null;
        var map = new YamlMappingNode();
        foreach (var f in nonEmpty)
            map.Add(YamlHelpers.Quoted(f.Key.Trim()), YamlHelpers.Quoted(f.Value.Trim()));
        return map;
    }

    private static string? NullIfWhiteSpace(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public bool Equals(Manifest? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Format == other.Format &&
               Title == other.Title &&
               Authors.SequenceEqual(other.Authors) &&
               Language == other.Language &&
               Quotes == other.Quotes &&
               Year == other.Year &&
               License == other.License &&
               Rights == other.Rights &&
               Cover == other.Cover &&
               EpubCss == other.EpubCss &&
               NullableSequenceEqual(FactFields, other.FactFields) &&
               NullableSequenceEqual(Words, other.Words) &&
               WordGoal == other.WordGoal &&
               Front.SequenceEqual(other.Front) &&
               Structure.SequenceEqual(other.Structure) &&
               Back.SequenceEqual(other.Back) &&
               Unknown.SequenceEqual(other.Unknown);
    }

    private static bool NullableSequenceEqual(List<string>? a, List<string>? b)
    {
        if (a is null && b is null) return true;
        if (a is null || b is null) return false;
        return a.SequenceEqual(b);
    }

    public override bool Equals(object? obj) => Equals(obj as Manifest);
    public override int GetHashCode() => HashCode.Combine(Format, Title, Language, Structure.Count);
}
