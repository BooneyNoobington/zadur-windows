using System.Text;

namespace Zadur.Core.Model;

public static class ManifestMerger
{
    public static Manifest Merge(Manifest? @base, Manifest ours, Manifest theirs)
    {
        var b = @base ?? CommonPart(ours, theirs);

        T Pick<T>(T baseVal, T oursVal, T theirsVal) =>
            EqualityComparer<T>.Default.Equals(oursVal, baseVal) ? theirsVal : oursVal;

        List<string> PickList(List<string>? baseVal, List<string>? oursVal, List<string>? theirsVal)
        {
            var bL = baseVal ?? [];
            var oL = oursVal ?? [];
            var tL = theirsVal ?? [];
            return oL.SequenceEqual(bL) ? [.. tL] : [.. oL];
        }

        var mergedStructure = MergeStructure(b.Structure, ours.Structure, theirs.Structure);
        var mergedFront = MergePages(b.Front, ours.Front, theirs.Front);
        var mergedBack = MergePages(b.Back, ours.Back, theirs.Back);

        // Deduplicate scenes: first occurrence in reading order wins; story beats front beats back
        var seenScenes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in mergedStructure)
        {
            if (node.Chapter is not null)
                DedupeChapter(node.Chapter, seenScenes);
            else if (node.Part is not null)
                foreach (var ch in node.Part.Chapters)
                    DedupeChapter(ch, seenScenes);
        }

        mergedFront = mergedFront.Where(p => seenScenes.Add(p.SceneId)).ToList();
        mergedBack = mergedBack.Where(p => seenScenes.Add(p.SceneId)).ToList();

        var mergedWordsRaw = MergeList(b.Words ?? [], ours.Words ?? [], theirs.Words ?? []);
        var mergedWords = mergedWordsRaw.Count > 0 ? Manifest.SortedWords(mergedWordsRaw) : null;

        var mergedUnknown = MergeUnknown(b.Unknown, ours.Unknown, theirs.Unknown);

        var factFields = (ours.FactFields, theirs.FactFields) switch
        {
            (null, null) => null,
            _ => PickList(b.FactFields, ours.FactFields, theirs.FactFields) is { Count: > 0 } ff ? ff : null
        };

        return new Manifest
        {
            Format = Math.Max(ours.Format, theirs.Format),
            Title = Pick(b.Title, ours.Title, theirs.Title),
            Authors = PickList(b.Authors, ours.Authors, theirs.Authors),
            Language = Pick(b.Language, ours.Language, theirs.Language),
            Quotes = Pick(b.Quotes, ours.Quotes, theirs.Quotes),
            Year = Pick(b.Year, ours.Year, theirs.Year),
            License = Pick(b.License, ours.License, theirs.License),
            Rights = Pick(b.Rights, ours.Rights, theirs.Rights),
            Cover = Pick(b.Cover, ours.Cover, theirs.Cover),
            EpubCss = Pick(b.EpubCss, ours.EpubCss, theirs.EpubCss),
            FactFields = factFields,
            WordGoal = Pick(b.WordGoal, ours.WordGoal, theirs.WordGoal),
            Words = mergedWords,
            Front = mergedFront,
            Structure = mergedStructure,
            Back = mergedBack,
            Unknown = mergedUnknown
        };
    }

    public static void Place(this Manifest manifest, string sceneId, Manifest? reference)
    {
        if (manifest.HasText(sceneId))
            return;

        if (reference is not null)
        {
            var refChapter = reference.ChapterContaining(sceneId);
            if (refChapter is not null)
            {
                var target = manifest.ChapterWithId(refChapter.Id);
                if (target is not null)
                {
                    var refIdx = refChapter.SceneIds.IndexOf(sceneId);
                    string? predecessor = null;
                    for (var i = refIdx - 1; i >= 0; i--)
                    {
                        if (target.SceneIds.Contains(refChapter.SceneIds[i]))
                        {
                            predecessor = refChapter.SceneIds[i];
                            break;
                        }
                    }
                    manifest.InsertScene(sceneId, target.Id, predecessor);
                    return;
                }
            }
        }

        var fallback = manifest.Chapters.LastOrDefault();
        if (fallback is not null)
            fallback.SceneIds.Add(sceneId);
    }

    public static void PutBack(this Manifest manifest, string sceneId, Manifest? ours, Manifest? theirs)
    {
        if (manifest.HasText(sceneId))
            return;

        var source = ours?.HasText(sceneId) == true ? ours : theirs;
        if (source is null)
        {
            manifest.Place(sceneId, null);
            return;
        }

        var page = source.Page(sceneId);
        if (page is not null)
        {
            manifest.InsertPage(page);
            return;
        }

        manifest.Place(sceneId, source);
    }

    public static List<T> MergeList<T>(IReadOnlyList<T> @base, IReadOnlyList<T> ours, IReadOnlyList<T> theirs)
        where T : notnull
    {
        if (ours.SequenceEqual(@base)) return [.. theirs];
        if (theirs.SequenceEqual(@base)) return [.. ours];

        var baseSet = @base.ToHashSet();
        var theirsSet = theirs.ToHashSet();

        // Removal beats move
        var result = ours.Where(item => !baseSet.Contains(item) || theirsSet.Contains(item)).ToList();
        var inResult = result.ToHashSet();

        // Insert additions from theirs right after their nearest predecessor already in result
        for (var i = 0; i < theirs.Count; i++)
        {
            var item = theirs[i];
            if (baseSet.Contains(item) || inResult.Contains(item))
                continue;

            var insertAt = 0;
            for (var j = i - 1; j >= 0; j--)
            {
                var predIdx = result.IndexOf(theirs[j]);
                if (predIdx >= 0)
                {
                    insertAt = predIdx + 1;
                    break;
                }
            }
            result.Insert(insertAt, item);
            inResult.Add(item);
        }

        return result;
    }

    private static List<Fact> MergeFacts(List<Fact> @base, List<Fact> ours, List<Fact> theirs)
    {
        var bMap = @base.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        var oMap = ours.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        var tMap = theirs.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);

        var keys = MergeList(
            @base.Select(f => f.Key).ToList(),
            ours.Select(f => f.Key).ToList(),
            theirs.Select(f => f.Key).ToList());

        var result = new List<Fact>();
        foreach (var key in keys)
        {
            bMap.TryGetValue(key, out var bv);
            oMap.TryGetValue(key, out var ov);
            tMap.TryGetValue(key, out var tv);
            var val = string.Equals(ov, bv, StringComparison.Ordinal) ? tv : ov;
            if (!string.IsNullOrWhiteSpace(val))
                result.Add(new Fact(key, val));
        }
        return result;
    }

    private static List<BookPage> MergePages(List<BookPage> @base, List<BookPage> ours, List<BookPage> theirs)
    {
        var mergedIds = MergeList(
            @base.Select(p => p.SceneId).ToList(),
            ours.Select(p => p.SceneId).ToList(),
            theirs.Select(p => p.SceneId).ToList());

        var bById = @base.ToDictionary(p => p.SceneId);
        var oById = ours.ToDictionary(p => p.SceneId);
        var tById = theirs.ToDictionary(p => p.SceneId);

        var result = new List<BookPage>();
        foreach (var id in mergedIds)
        {
            bById.TryGetValue(id, out var bp);
            oById.TryGetValue(id, out var op);
            tById.TryGetValue(id, out var tp);
            var kind = op is null ? tp!.Kind : (bp is not null && op.Kind == bp.Kind && tp is not null ? tp.Kind : op.Kind);
            result.Add(new BookPage(kind, id));
        }
        return result;
    }

    private static List<StructureNode> MergeStructure(
        List<StructureNode> @base, List<StructureNode> ours, List<StructureNode> theirs)
    {
        var bNodes = @base.ToDictionary(n => n.Id);
        var oNodes = ours.ToDictionary(n => n.Id);
        var tNodes = theirs.ToDictionary(n => n.Id);

        var bChaps = FlattenChapters(@base);
        var oChaps = FlattenChapters(ours);
        var tChaps = FlattenChapters(theirs);

        var nodeIds = MergeList(
            @base.Select(n => n.Id).ToList(),
            ours.Select(n => n.Id).ToList(),
            theirs.Select(n => n.Id).ToList());

        var result = new List<StructureNode>();
        foreach (var id in nodeIds)
        {
            bNodes.TryGetValue(id, out var bn);
            oNodes.TryGetValue(id, out var on);
            tNodes.TryGetValue(id, out var tn);

            if ((on?.Part ?? tn?.Part) is not null)
            {
                var bp = bn?.Part;
                var op = on?.Part;
                var tp = tn?.Part;
                var title = op is null ? tp!.Title : (bp is not null && op.Title == bp.Title && tp is not null ? tp.Title : op.Title);
                var facts = MergeFacts(bp?.Facts ?? [], op?.Facts ?? [], tp?.Facts ?? []);
                var chIds = MergeList(
                    bp?.Chapters.Select(c => c.Id).ToList() ?? [],
                    op?.Chapters.Select(c => c.Id).ToList() ?? [],
                    tp?.Chapters.Select(c => c.Id).ToList() ?? []);
                var chapters = chIds.Select(cid => MergeChapter(
                    bChaps.GetValueOrDefault(cid),
                    oChaps.GetValueOrDefault(cid),
                    tChaps.GetValueOrDefault(cid))).ToList();
                result.Add(StructureNode.FromPart(new Part(id, title, chapters, facts)));
            }
            else
            {
                var ch = MergeChapter(
                    bChaps.GetValueOrDefault(id),
                    oChaps.GetValueOrDefault(id),
                    tChaps.GetValueOrDefault(id));
                result.Add(StructureNode.FromChapter(ch));
            }
        }
        return result;
    }

    private static Chapter MergeChapter(Chapter? b, Chapter? o, Chapter? t)
    {
        var title = o is null ? t!.Title : (b is not null && o.Title == b.Title && t is not null ? t.Title : o.Title);
        var scenes = MergeList(b?.SceneIds ?? [], o?.SceneIds ?? [], t?.SceneIds ?? []);
        var facts = MergeFacts(b?.Facts ?? [], o?.Facts ?? [], t?.Facts ?? []);
        return new Chapter((o ?? t ?? b)!.Id, title, scenes, facts);
    }

    private static Dictionary<string, Chapter> FlattenChapters(List<StructureNode> nodes)
    {
        var map = new Dictionary<string, Chapter>(StringComparer.Ordinal);
        foreach (var n in nodes)
        {
            if (n.Chapter is not null) map[n.Chapter.Id] = n.Chapter;
            else if (n.Part is not null)
                foreach (var c in n.Part.Chapters) map[c.Id] = c;
        }
        return map;
    }

    private static void DedupeChapter(Chapter ch, HashSet<string> seen)
    {
        ch.SceneIds.RemoveAll(id => !seen.Add(id));
    }

    private static List<UnknownYamlKey> MergeUnknown(
        List<UnknownYamlKey> @base, List<UnknownYamlKey> ours, List<UnknownYamlKey> theirs)
    {
        var bMap = @base.ToDictionary(u => u.Key);
        var oMap = ours.ToDictionary(u => u.Key);
        var tMap = theirs.ToDictionary(u => u.Key);

        var keys = ours.Select(u => u.Key).Concat(theirs.Select(u => u.Key)).Distinct(StringComparer.Ordinal);
        var result = new List<UnknownYamlKey>();
        foreach (var key in keys)
        {
            bMap.TryGetValue(key, out var bu);
            oMap.TryGetValue(key, out var ou);
            tMap.TryGetValue(key, out var tu);
            var chosen = Equals(ou, bu) ? tu : ou;
            if (chosen is not null)
                result.Add(new UnknownYamlKey(key, YamlHelpers.CloneNode(chosen.Value)));
        }
        return result;
    }

    private static Manifest CommonPart(Manifest ours, Manifest theirs)
    {
        var theirScenes = theirs.SceneIds.ToHashSet(StringComparer.Ordinal);
        var theirChaps = theirs.Chapters.ToDictionary(c => c.Id);
        var theirWords = (theirs.Words ?? []).ToHashSet(StringComparer.Ordinal);
        var theirFront = theirs.Front.ToDictionary(p => p.SceneId);
        var theirBack = theirs.Back.ToDictionary(p => p.SceneId);
        var theirUnknown = theirs.Unknown.ToDictionary(u => u.Key);

        var commonStruct = new List<StructureNode>();
        foreach (var node in ours.Structure)
        {
            if (node.Chapter is not null && theirChaps.TryGetValue(node.Chapter.Id, out var tch))
            {
                commonStruct.Add(StructureNode.FromChapter(new Chapter(
                    node.Chapter.Id,
                    node.Chapter.Title == tch.Title ? node.Chapter.Title : string.Empty,
                    node.Chapter.SceneIds.Where(theirScenes.Contains).ToList(),
                    node.Chapter.Facts.Intersect(tch.Facts).ToList())));
            }
            else if (node.Part is not null)
            {
                var tPart = theirs.Structure.FirstOrDefault(n => n.Part?.Id == node.Part.Id)?.Part;
                if (tPart is not null)
                {
                    var sharedChs = node.Part.Chapters
                        .Where(c => theirChaps.ContainsKey(c.Id))
                        .Select(c => new Chapter(
                            c.Id,
                            c.Title == theirChaps[c.Id].Title ? c.Title : string.Empty,
                            c.SceneIds.Where(theirScenes.Contains).ToList(),
                            c.Facts.Intersect(theirChaps[c.Id].Facts).ToList()))
                        .ToList();
                    commonStruct.Add(StructureNode.FromPart(new Part(
                        node.Part.Id,
                        node.Part.Title == tPart.Title ? node.Part.Title : string.Empty,
                        sharedChs,
                        node.Part.Facts.Intersect(tPart.Facts).ToList())));
                }
            }
        }

        return new Manifest
        {
            Format = Math.Min(ours.Format, theirs.Format),
            Title = ours.Title == theirs.Title ? ours.Title : string.Empty,
            Authors = ours.Authors.SequenceEqual(theirs.Authors) ? [.. ours.Authors] : [],
            Language = ours.Language == theirs.Language ? ours.Language : string.Empty,
            Quotes = ours.Quotes == theirs.Quotes ? ours.Quotes : null,
            Year = ours.Year == theirs.Year ? ours.Year : null,
            License = ours.License == theirs.License ? ours.License : null,
            Rights = ours.Rights == theirs.Rights ? ours.Rights : null,
            Cover = ours.Cover == theirs.Cover ? ours.Cover : null,
            EpubCss = ours.EpubCss == theirs.EpubCss ? ours.EpubCss : null,
            FactFields = ours.FactFields is not null && theirs.FactFields is not null && ours.FactFields.SequenceEqual(theirs.FactFields)
                ? [.. ours.FactFields] : null,
            WordGoal = ours.WordGoal == theirs.WordGoal ? ours.WordGoal : null,
            Words = (ours.Words ?? []).Where(theirWords.Contains).ToList(),
            Front = ours.Front.Where(p => theirFront.ContainsKey(p.SceneId)).ToList(),
            Structure = commonStruct,
            Back = ours.Back.Where(p => theirBack.ContainsKey(p.SceneId)).ToList(),
            Unknown = ours.Unknown.Where(u => theirUnknown.TryGetValue(u.Key, out var tu) && Equals(u, tu)).ToList()
        };
    }
}

public static class SceneMerger
{
    public static (SceneFile Scene, bool BothChangedProse) MergingParts(SceneFile? @base, SceneFile ours, SceneFile theirs)
    {
        var merged = SceneFile.MergingFrontMatter(@base, ours, theirs);
        var baseBody = @base?.Body ?? string.Empty;

        if (ours.Body == theirs.Body)
        {
            merged.Body = ours.Body;
            return (merged, false);
        }

        if (ours.Body == baseBody)
        {
            merged.Body = theirs.Body;
            return (merged, false);
        }

        if (theirs.Body == baseBody)
        {
            merged.Body = ours.Body;
            return (merged, false);
        }

        merged.Body = ours.Body;
        return (merged, true);
    }
}

public abstract record ConflictSegment
{
    public sealed record Same(string Text) : ConflictSegment;
    public sealed record Conflict(string Main, string Experiment) : ConflictSegment;

    public static List<ConflictSegment>? Parse(string text)
    {
        var normalized = text.Replace("\r\n", "\n");
        var lines = normalized.Split('\n');
        var segments = new List<ConflictSegment>();
        var state = 0; // 0=normal, 1=ours, 2=base(diff3), 3=theirs
        var sameBuf = new StringBuilder();
        var oursBuf = new StringBuilder();
        var theirsBuf = new StringBuilder();
        var hasConflict = false;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var withNl = i < lines.Length - 1 ? line + "\n" : line;

            if (state == 0 && line.StartsWith("<<<<<<<", StringComparison.Ordinal))
            {
                if (sameBuf.Length > 0)
                {
                    segments.Add(new Same(sameBuf.ToString()));
                    sameBuf.Clear();
                }
                oursBuf.Clear();
                theirsBuf.Clear();
                state = 1;
                hasConflict = true;
            }
            else if (state == 1 && line.StartsWith("|||||||", StringComparison.Ordinal))
            {
                state = 2;
            }
            else if ((state == 1 || state == 2) && line.StartsWith("=======", StringComparison.Ordinal))
            {
                state = 3;
            }
            else if (state == 3 && line.StartsWith(">>>>>>>", StringComparison.Ordinal))
            {
                segments.Add(new Conflict(oursBuf.ToString(), theirsBuf.ToString()));
                state = 0;
            }
            else
            {
                switch (state)
                {
                    case 0: sameBuf.Append(withNl); break;
                    case 1: oursBuf.Append(withNl); break;
                    case 2: break; // skip diff3 base
                    case 3: theirsBuf.Append(withNl); break;
                }
            }
        }

        if (!hasConflict || state != 0)
            return null;

        if (sameBuf.Length > 0)
            segments.Add(new Same(sameBuf.ToString()));

        return segments;
    }
}

public abstract record MergeConflictKind
{
    public sealed record Text(List<ConflictSegment> Segments) : MergeConflictKind;
    public sealed record DeletedInMain : MergeConflictKind;
    public sealed record DeletedInExperiment : MergeConflictKind;
    public sealed record Whole : MergeConflictKind;
}

public sealed record MergeConflict(string Path, MergeConflictKind Kind)
{
    public string Id => Path;

    public string? SceneId =>
        Path.StartsWith(SceneFile.Folder + "/", StringComparison.Ordinal) &&
        Path.EndsWith(".md", StringComparison.Ordinal)
            ? Path[(SceneFile.Folder.Length + 1)..^3]
            : null;
}

public abstract record ConflictResolution
{
    public sealed record ResolvedText(string Text) : ConflictResolution;
    public sealed record Keep : ConflictResolution;
    public sealed record Delete : ConflictResolution;
    public sealed record Main : ConflictResolution;
    public sealed record Experiment : ConflictResolution;
}

public sealed class MergeDecisions
{
    public abstract record Choice
    {
        public sealed record Main : Choice;
        public sealed record Experiment : Choice;
        public sealed record Both : Choice;
        public sealed record Custom(string Text) : Choice;
    }

    public Dictionary<string, Dictionary<int, Choice>> Passages { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, ConflictResolution> WholeFile { get; } = new(StringComparer.Ordinal);

    public bool IsResolved(MergeConflict conflict)
    {
        if (conflict.Kind is MergeConflictKind.Text t)
        {
            if (!Passages.TryGetValue(conflict.Path, out var map))
                return false;
            var conflictCount = t.Segments.Count(s => s is ConflictSegment.Conflict);
            for (var i = 0; i < conflictCount; i++)
                if (!map.ContainsKey(i)) return false;
            return true;
        }
        return WholeFile.ContainsKey(conflict.Path);
    }

    public ConflictResolution? ResolutionFor(MergeConflict conflict)
    {
        if (!IsResolved(conflict))
            return null;

        if (conflict.Kind is MergeConflictKind.Text t)
        {
            var map = Passages[conflict.Path];
            var sb = new StringBuilder();
            var idx = 0;
            foreach (var seg in t.Segments)
            {
                if (seg is ConflictSegment.Same s)
                {
                    sb.Append(s.Text);
                }
                else if (seg is ConflictSegment.Conflict c)
                {
                    var choice = map[idx++];
                    switch (choice)
                    {
                        case Choice.Main:
                            sb.Append(c.Main);
                            break;
                        case Choice.Experiment:
                            sb.Append(c.Experiment);
                            break;
                        case Choice.Both:
                            sb.Append(c.Main);
                            if (c.Main.Length > 0)
                                sb.Append(c.Main.EndsWith('\n') ? "\n" : "\n\n");
                            sb.Append(c.Experiment);
                            break;
                        case Choice.Custom custom:
                            var txt = YamlHelpers.NormalizeLf(custom.Text);
                            sb.Append(txt);
                            if (txt.Length > 0 && !txt.EndsWith('\n'))
                                sb.Append('\n');
                            break;
                    }
                }
            }
            return new ConflictResolution.ResolvedText(sb.ToString());
        }

        return WholeFile[conflict.Path];
    }
}
