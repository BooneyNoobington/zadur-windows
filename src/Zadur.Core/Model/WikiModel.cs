using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Zadur.Core.Model;

public enum WikiKind
{
    Character,
    Place,
    Term,
    Note
}

public static class WikiKindExtensions
{
    public static string ToYamlValue(this WikiKind kind) => kind switch
    {
        WikiKind.Character => "character",
        WikiKind.Place => "place",
        WikiKind.Term => "term",
        _ => "note"
    };

    public static WikiKind ParseWikiKind(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "character" => WikiKind.Character,
        "place" => WikiKind.Place,
        "term" => WikiKind.Term,
        _ => WikiKind.Note
    };

    public static string Singular(this WikiKind kind) => kind switch
    {
        WikiKind.Character => "Figur",
        WikiKind.Place => "Ort",
        WikiKind.Term => "Begriff",
        _ => "Notiz"
    };

    public static string Plural(this WikiKind kind) => kind switch
    {
        WikiKind.Character => "Figuren",
        WikiKind.Place => "Orte",
        WikiKind.Term => "Begriffe",
        _ => "Notizen"
    };
}

public sealed class WikiEntry
{
    public const string Folder = "wiki";
    private static readonly HashSet<string> KnownKeys = new(StringComparer.Ordinal)
    {
        "title", "kind", "aliases", "facts", "notMeant"
    };

    public string Id { get; set; }
    public string Title { get; set; }
    public WikiKind Kind { get; set; }
    public List<string> Aliases { get; set; } = [];
    public List<Fact> Facts { get; set; } = [];
    public string Body { get; set; } = string.Empty;
    public List<string> NotMeant { get; set; } = [];
    public List<UnknownYamlKey> Unknown { get; set; } = [];

    public WikiEntry(string id, string title, WikiKind kind = WikiKind.Note)
    {
        Id = id;
        Title = title;
        Kind = kind;
    }

    public string RelativePath => $"{Folder}/{Id}.md";

    public List<string> Names =>
        new[] { Title }.Concat(Aliases)
            .Select(n => n.Trim())
            .Where(n => n.Length >= 2)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public string Summary
    {
        get
        {
            foreach (var raw in Body.Split('\n'))
            {
                var line = raw.Trim();
                if (!string.IsNullOrEmpty(line))
                    return line.Length > 140 ? line[..140] + "…" : line;
            }
            return string.Empty;
        }
    }

    public static WikiEntry Parse(string id, string text)
    {
        var normalized = YamlHelpers.NormalizeLf(text);
        var (_, yaml, body) = SceneFile.SplitFrontMatter(normalized);
        var map = yaml is not null ? YamlHelpers.ParseMapping(yaml) : null;
        if (map is null)
            return new WikiEntry(id, id, WikiKind.Note) { Body = normalized };

        var title = map.GetString("title")?.Trim();
        var entry = new WikiEntry(
            id,
            string.IsNullOrEmpty(title) ? id : title,
            WikiKindExtensions.ParseWikiKind(map.GetString("kind")))
        {
            Body = body
        };

        if (map.TryGetNode("aliases", out var aNode) && aNode is YamlSequenceNode aSeq)
            entry.Aliases = aSeq.Children.OfType<YamlScalarNode>()
                .Select(s => s.Value?.Trim() ?? string.Empty)
                .Where(v => !string.IsNullOrEmpty(v))
                .ToList();

        if (map.TryGetNode("facts", out var fNode) && fNode is YamlMappingNode fMap)
        {
            foreach (var kv in fMap.Children)
            {
                if (kv.Key is YamlScalarNode k && kv.Value is YamlScalarNode v &&
                    !string.IsNullOrWhiteSpace(k.Value) && !string.IsNullOrWhiteSpace(v.Value))
                {
                    entry.Facts.Add(new Fact(k.Value.Trim(), v.Value.Trim()));
                }
            }
        }

        if (map.TryGetNode("notMeant", out var nmNode) && nmNode is YamlSequenceNode nmSeq)
            entry.NotMeant = nmSeq.Children.OfType<YamlScalarNode>()
                .Select(s => s.Value?.Trim() ?? string.Empty)
                .Where(v => !string.IsNullOrEmpty(v))
                .ToList();

        foreach (var kv in map.Children)
        {
            if (kv.Key is YamlScalarNode k && k.Value is not null && !KnownKeys.Contains(k.Value))
                entry.Unknown.Add(new UnknownYamlKey(k.Value, YamlHelpers.CloneNode(kv.Value)));
        }

        return entry;
    }

    public string Serialized()
    {
        var map = new YamlMappingNode();
        map.Add(YamlHelpers.Plain("title"), YamlHelpers.Quoted(Title));
        map.Add(YamlHelpers.Plain("kind"), YamlHelpers.Plain(Kind.ToYamlValue()));

        var aliases = Aliases.Select(a => a.Trim()).Where(a => !string.IsNullOrEmpty(a)).ToList();
        if (aliases.Count > 0)
        {
            var seq = new YamlSequenceNode();
            foreach (var a in aliases) seq.Add(YamlHelpers.Quoted(a));
            map.Add(YamlHelpers.Plain("aliases"), seq);
        }

        var facts = Facts.Where(f => !string.IsNullOrWhiteSpace(f.Key) && !string.IsNullOrWhiteSpace(f.Value)).ToList();
        if (facts.Count > 0)
        {
            var fMap = new YamlMappingNode();
            foreach (var f in facts)
                fMap.Add(YamlHelpers.Quoted(f.Key.Trim()), YamlHelpers.Quoted(f.Value.Trim()));
            map.Add(YamlHelpers.Plain("facts"), fMap);
        }

        var notMeant = NotMeant.Select(n => n.Trim()).Where(n => !string.IsNullOrEmpty(n)).ToList();
        if (notMeant.Count > 0)
        {
            var seq = new YamlSequenceNode();
            foreach (var n in notMeant) seq.Add(YamlHelpers.Quoted(n));
            map.Add(YamlHelpers.Plain("notMeant"), seq);
        }

        foreach (var u in Unknown)
            map.Add(YamlHelpers.Plain(u.Key), YamlHelpers.CloneNode(u.Value));

        var yaml = YamlHelpers.EmitNode(map);
        return $"---\n{yaml}---\n{YamlHelpers.NormalizeLf(Body)}";
    }
}

public static class WikiMatcher
{
    public readonly record struct WikiMatch(int Start, int Length, string Name, string FullMatch);

    public const string Suffix = @"(?:s|’s|'s|(?<=[sßxzSXZ])ens)?";

    public static Regex? BuildRegex(IEnumerable<string> names)
    {
        var distinct = names
            .Select(n => n.Trim())
            .Where(n => n.Length >= 2)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(n => n.Length)
            .ToList();

        if (distinct.Count == 0)
            return null;

        var alternation = string.Join("|", distinct.Select(Regex.Escape));
        var pattern = $@"(?<![\p{{L}}\p{{N}}])({alternation}){Suffix}(?![\p{{L}}\p{{N}}])";
        return new Regex(pattern, RegexOptions.Compiled);
    }

    public static List<WikiMatch> Matches(string text, Regex? regex, ISet<string>? excluding = null)
    {
        var list = new List<WikiMatch>();
        if (regex is null || string.IsNullOrEmpty(text))
            return list;

        foreach (Match m in regex.Matches(text))
        {
            var full = m.Value;
            if (excluding is not null && excluding.Contains(full))
                continue;
            list.Add(new WikiMatch(m.Index, m.Length, m.Groups[1].Value, full));
        }
        return list;
    }
}

public sealed class WikiFolder(string bookDir)
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public string FolderPath => Path.Combine(bookDir, WikiEntry.Folder);

    public List<WikiEntry> Entries()
    {
        if (!Directory.Exists(FolderPath))
            return [];

        var de = CultureInfo.GetCultureInfo("de-DE").CompareInfo;
        var entries = new List<WikiEntry>();
        foreach (var file in Directory.EnumerateFiles(FolderPath, "*.md"))
        {
            var id = Path.GetFileNameWithoutExtension(file).Normalize(NormalizationForm.FormC);
            var text = File.ReadAllText(file, Encoding.UTF8);
            entries.Add(WikiEntry.Parse(id, text));
        }

        entries.Sort((a, b) =>
        {
            var kc = a.Kind.CompareTo(b.Kind);
            if (kc != 0) return kc;
            return de.Compare(a.Title, b.Title, CompareOptions.IgnoreCase);
        });
        return entries;
    }

    public void Save(WikiEntry entry)
    {
        Directory.CreateDirectory(FolderPath);
        var path = Path.Combine(FolderPath, entry.Id + ".md");
        var bytes = Utf8NoBom.GetBytes(entry.Serialized());
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            return;
        File.WriteAllBytes(path, bytes);
    }

    public WikiEntry Create(string title, WikiKind kind)
    {
        var existingIds = Directory.Exists(FolderPath)
            ? Directory.EnumerateFiles(FolderPath, "*.md")
                .Select(f => Path.GetFileNameWithoutExtension(f).Normalize(NormalizationForm.FormC))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var baseSlug = Slug.Make(title).ToLowerInvariant();
        if (string.IsNullOrEmpty(baseSlug)) baseSlug = "eintrag";
        var id = baseSlug;
        var n = 2;
        while (existingIds.Contains(id))
        {
            id = $"{baseSlug}-{n}";
            n++;
        }

        var entry = new WikiEntry(id, title.Trim(), kind);
        Save(entry);
        return entry;
    }

    public void Delete(WikiEntry entry)
    {
        var path = Path.Combine(FolderPath, entry.Id + ".md");
        if (File.Exists(path))
            File.Delete(path);
    }

    public WikiEntry? EntryNamed(string name)
    {
        var wanted = name.Trim();
        if (string.IsNullOrEmpty(wanted))
            return null;

        var all = Entries();
        return all.FirstOrDefault(e =>
            string.Equals(e.Title, wanted, StringComparison.OrdinalIgnoreCase) ||
            e.Aliases.Any(a => string.Equals(a, wanted, StringComparison.OrdinalIgnoreCase)));
    }

    public List<(string SceneId, int Count)> Appearances(
        WikiEntry entry,
        IReadOnlyList<string> sceneIds,
        Func<string, string?> readSceneBody,
        IReadOnlyList<WikiEntry>? allEntries = null)
    {
        var all = allEntries ?? Entries();
        var ownNames = entry.Names.ToHashSet(StringComparer.Ordinal);
        if (ownNames.Count == 0)
            return [];

        var combinedRegex = WikiMatcher.BuildRegex(all.SelectMany(e => e.Names));
        if (combinedRegex is null)
            return [];

        var excluded = entry.NotMeant.ToHashSet(StringComparer.Ordinal);
        var result = new List<(string, int)>();
        foreach (var id in sceneIds)
        {
            var body = readSceneBody(id);
            if (string.IsNullOrEmpty(body)) continue;
            var stripped = TextStats.StripComments(body);
            var count = WikiMatcher.Matches(stripped, combinedRegex)
                .Count(m => ownNames.Contains(m.Name) && !excluded.Contains(m.FullMatch));
            if (count > 0)
                result.Add((id, count));
        }
        return result;
    }

    public (int Start, int Length)? FirstMention(
        WikiEntry entry,
        string rawBody,
        IReadOnlyList<WikiEntry>? allEntries = null)
    {
        var all = allEntries ?? Entries();
        var ownNames = entry.Names.ToHashSet(StringComparer.Ordinal);
        if (ownNames.Count == 0 || string.IsNullOrEmpty(rawBody))
            return null;

        var combinedRegex = WikiMatcher.BuildRegex(all.SelectMany(e => e.Names));
        if (combinedRegex is null)
            return null;

        var excluded = entry.NotMeant.ToHashSet(StringComparer.Ordinal);
        foreach (var m in WikiMatcher.Matches(rawBody, combinedRegex))
        {
            if (ownNames.Contains(m.Name) && !excluded.Contains(m.FullMatch))
                return (m.Start, m.Length);
        }
        return null;
    }
}
