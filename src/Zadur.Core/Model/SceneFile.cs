using YamlDotNet.RepresentationModel;

namespace Zadur.Core.Model;

public enum SceneStatus
{
    Draft,
    Revised,
    Done
}

public static class SceneStatusExtensions
{
    public static string ToYamlValue(this SceneStatus status) => status switch
    {
        SceneStatus.Draft => "draft",
        SceneStatus.Revised => "revised",
        SceneStatus.Done => "done",
        _ => "draft"
    };

    public static SceneStatus? ParseSceneStatus(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "draft" => SceneStatus.Draft,
        "revised" => SceneStatus.Revised,
        "done" => SceneStatus.Done,
        _ => null
    };

    public static string Label(this SceneStatus status) => status switch
    {
        SceneStatus.Draft => "Entwurf",
        SceneStatus.Revised => "Überarbeitet",
        SceneStatus.Done => "Fertig",
        _ => "Entwurf"
    };
}

public sealed class SceneFile
{
    public const string Folder = "scenes";
    public const string DeviceFolder = ".local";

    public string Id { get; }
    public string Body { get; set; }

    private string? _rawHeader;
    internal YamlMappingNode Meta { get; private set; }

    public SceneFile(string id, string body = "", string? title = null, SceneStatus? status = null, string? synopsis = null, List<Fact>? facts = null)
    {
        Id = id;
        Body = body;
        Meta = new YamlMappingNode();
        _rawHeader = null;
        if (!string.IsNullOrWhiteSpace(title)) Title = title;
        if (status is not null) Status = status;
        if (!string.IsNullOrWhiteSpace(synopsis)) Synopsis = synopsis;
        if (facts is { Count: > 0 }) FactList = facts;
    }

    private SceneFile(string id, string body, string? rawHeader, YamlMappingNode meta)
    {
        Id = id;
        Body = body;
        _rawHeader = rawHeader;
        Meta = meta;
    }

    public string? Title
    {
        get => NullIfEmpty(Meta.GetString("title"));
        set => SetScalar("title", NullIfEmpty(value), quoted: true);
    }

    public SceneStatus? Status
    {
        get => SceneStatusExtensions.ParseSceneStatus(Meta.GetString("status"));
        set => SetScalar("status", value?.ToYamlValue(), quoted: false);
    }

    public string? Synopsis
    {
        get => NullIfEmpty(Meta.GetString("synopsis"));
        set => SetScalar("synopsis", NullIfEmpty(value), quoted: true, literalIfMultiline: true);
    }

    public List<Fact> FactList
    {
        get
        {
            var result = new List<Fact>();
            if (Meta.TryGetNode("facts", out var node) && node is YamlMappingNode fMap)
            {
                foreach (var kv in fMap.Children)
                {
                    if (kv.Key is YamlScalarNode k && kv.Value is YamlScalarNode v &&
                        !string.IsNullOrWhiteSpace(k.Value) && !string.IsNullOrWhiteSpace(v.Value))
                    {
                        result.Add(new Fact(k.Value.Trim(), v.Value.Trim()));
                    }
                }
            }
            return result;
        }
        set
        {
            var cleaned = value
                .Where(f => !string.IsNullOrWhiteSpace(f.Key) && !string.IsNullOrWhiteSpace(f.Value))
                .Select(f => new Fact(f.Key.Trim(), f.Value.Trim()))
                .ToList();

            var existing = FactList;
            if (existing.SequenceEqual(cleaned))
                return;

            _rawHeader = null;
            RemoveKey("facts");
            if (cleaned.Count > 0)
            {
                var map = new YamlMappingNode();
                foreach (var f in cleaned)
                    map.Add(YamlHelpers.Quoted(f.Key), YamlHelpers.Quoted(f.Value));
                Meta.Add(YamlHelpers.Plain("facts"), map);
            }
        }
    }

    public string DisplayTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Title))
                return Title!;
            var opening = TextStats.Opening(Body);
            return string.IsNullOrEmpty(opening) ? "Leere Szene" : opening;
        }
    }

    public static SceneFile Parse(string id, string text)
    {
        var (header, yaml, body) = SplitFrontMatter(text);
        if (header is null || yaml is null)
            return new SceneFile(id, text, null, new YamlMappingNode());

        var mapping = YamlHelpers.ParseMapping(yaml);
        if (mapping is null)
            return new SceneFile(id, text, null, new YamlMappingNode());

        return new SceneFile(id, body, header, mapping);
    }

    public static (string? Header, string? Yaml, string Body) SplitFrontMatter(string text)
    {
        // Strict LF front matter, matching ZadurKit exactly
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
            return (null, null, text);

        var pos = 4;
        while (pos <= text.Length)
        {
            var isLineStart = pos == 4 || text[pos - 1] == '\n';
            if (isLineStart && text.AsSpan(pos).StartsWith("---", StringComparison.Ordinal))
            {
                var afterClose = pos + 3;
                if (afterClose == text.Length || text[afterClose] == '\n')
                {
                    var yaml = text[4..pos];
                    var headerEnd = afterClose < text.Length && text[afterClose] == '\n' ? afterClose + 1 : afterClose;
                    var header = text[..headerEnd];
                    var body = text[headerEnd..];
                    return (header, yaml, body);
                }
            }

            var nextNewline = text.IndexOf('\n', pos);
            if (nextNewline < 0)
                break;
            pos = nextNewline + 1;
        }

        return (null, null, text);
    }

    public string Serialized()
    {
        if (_rawHeader is not null)
            return _rawHeader + Body;

        if (Meta.Children.Count == 0)
            return Body;

        var yaml = YamlHelpers.EmitNode(Meta);
        return $"---\n{yaml}---\n{Body}";
    }

    internal static SceneFile MergingFrontMatter(SceneFile? @base, SceneFile ours, SceneFile theirs)
    {
        var mergedMeta = new YamlMappingNode();
        var keys = new List<string>();
        foreach (var kv in ours.Meta.Children)
            if (kv.Key is YamlScalarNode k && k.Value is not null) keys.Add(k.Value);
        foreach (var kv in theirs.Meta.Children)
            if (kv.Key is YamlScalarNode k && k.Value is not null && !keys.Contains(k.Value)) keys.Add(k.Value);

        foreach (var key in keys)
        {
            var bNode = @base?.Meta.GetNode(key);
            var oNode = ours.Meta.GetNode(key);
            var tNode = theirs.Meta.GetNode(key);

            var bStr = bNode is null ? null : YamlHelpers.EmitNode(bNode);
            var oStr = oNode is null ? null : YamlHelpers.EmitNode(oNode);

            // 3-way pick: if ours == base, take theirs; else keep ours
            var chosen = string.Equals(oStr, bStr, StringComparison.Ordinal) ? tNode : oNode;
            if (chosen is not null)
                mergedMeta.Add(YamlHelpers.Plain(key), YamlHelpers.CloneNode(chosen));
        }

        var oursStr = YamlHelpers.EmitNode(ours.Meta);
        var mergedStr = YamlHelpers.EmitNode(mergedMeta);
        var keepRaw = string.Equals(oursStr, mergedStr, StringComparison.Ordinal) ? ours._rawHeader : null;
        return new SceneFile(ours.Id, ours.Body, keepRaw, mergedMeta);
    }

    public SceneFile Clone() =>
        new(Id, Body, _rawHeader, (YamlMappingNode)YamlHelpers.CloneNode(Meta));

    private void SetScalar(string key, string? value, bool quoted, bool literalIfMultiline = false)
    {
        var current = Meta.GetString(key);
        if (string.Equals(current, value, StringComparison.Ordinal))
            return;

        _rawHeader = null;
        RemoveKey(key);
        if (value is not null)
        {
            var node = literalIfMultiline
                ? YamlHelpers.LiteralOrQuoted(YamlHelpers.NormalizeLf(value))
                : quoted ? YamlHelpers.Quoted(value) : YamlHelpers.Plain(value);
            Meta.Add(YamlHelpers.Plain(key), node);
        }
    }

    private void RemoveKey(string key)
    {
        var existing = Meta.Children.Keys.OfType<YamlScalarNode>().FirstOrDefault(k => k.Value == key);
        if (existing is not null)
            Meta.Children.Remove(existing);
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
