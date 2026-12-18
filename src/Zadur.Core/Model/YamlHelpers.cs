using System.Text;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Zadur.Core.Model;

public sealed record UnknownYamlKey(string Key, YamlNode Value)
{
    public bool Equals(UnknownYamlKey? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return string.Equals(Key, other.Key, StringComparison.Ordinal) &&
               string.Equals(YamlHelpers.EmitNode(Value), YamlHelpers.EmitNode(other.Value), StringComparison.Ordinal);
    }

    public override int GetHashCode() => HashCode.Combine(Key, YamlHelpers.EmitNode(Value));
}

public static class YamlHelpers
{
    public static YamlMappingNode? ParseMapping(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml))
            return null;

        try
        {
            using var reader = new StringReader(yaml);
            var stream = new YamlStream();
            stream.Load(reader);
            if (stream.Documents.Count == 0)
                return null;
            return stream.Documents[0].RootNode as YamlMappingNode;
        }
        catch
        {
            return null;
        }
    }

    public static string? GetString(this YamlMappingNode map, string key)
    {
        foreach (var pair in map.Children)
        {
            if (pair.Key is YamlScalarNode k && k.Value == key && pair.Value is YamlScalarNode v)
                return v.Value;
        }
        return null;
    }

    public static YamlNode? GetNode(this YamlMappingNode map, string key)
    {
        foreach (var pair in map.Children)
        {
            if (pair.Key is YamlScalarNode k && k.Value == key)
                return pair.Value;
        }
        return null;
    }

    public static bool TryGetNode(this YamlMappingNode map, string key, out YamlNode value)
    {
        foreach (var pair in map.Children)
        {
            if (pair.Key is YamlScalarNode k && k.Value == key)
            {
                value = pair.Value;
                return true;
            }
        }
        value = null!;
        return false;
    }

    public static YamlScalarNode Plain(string value) => new(value) { Style = ScalarStyle.Plain };

    public static YamlScalarNode Quoted(string value) => new(value) { Style = ScalarStyle.DoubleQuoted };

    public static YamlScalarNode LiteralOrQuoted(string value) =>
        value.Contains('\n')
            ? new YamlScalarNode(value) { Style = ScalarStyle.Literal }
            : new YamlScalarNode(value) { Style = ScalarStyle.DoubleQuoted };

    public static YamlNode CloneNode(YamlNode node)
    {
        return node switch
        {
            YamlScalarNode s => new YamlScalarNode(s.Value) { Style = s.Style, Tag = s.Tag },
            YamlSequenceNode seq => CloneSequence(seq),
            YamlMappingNode map => CloneMapping(map),
            _ => node
        };
    }

    private static YamlSequenceNode CloneSequence(YamlSequenceNode seq)
    {
        var copy = new YamlSequenceNode { Style = seq.Style, Tag = seq.Tag };
        foreach (var item in seq.Children)
            copy.Add(CloneNode(item));
        return copy;
    }

    private static YamlMappingNode CloneMapping(YamlMappingNode map)
    {
        var copy = new YamlMappingNode { Style = map.Style, Tag = map.Tag };
        foreach (var kv in map.Children)
            copy.Add(CloneNode(kv.Key), CloneNode(kv.Value));
        return copy;
    }

    public static string EmitNode(YamlNode node)
    {
        var sb = new StringBuilder();
        using (var writer = new StringWriter(sb) { NewLine = "\n" })
        {
            var emitter = new Emitter(writer, new EmitterSettings(
                bestIndent: 2,
                bestWidth: int.MaxValue,
                isCanonical: false,
                maxSimpleKeyLength: 1024));
            var doc = new YamlDocument(node);
            var stream = new YamlStream(doc);
            stream.Save(emitter, assignAnchors: false);
        }

        var output = sb.ToString().Replace("\r\n", "\n");
        // YamlStream.Save appends a trailing "...\n" document end marker; strip it to match Yams clean output.
        if (output.EndsWith("...\n", StringComparison.Ordinal))
            output = output[..^4];
        else if (output.EndsWith("...", StringComparison.Ordinal))
            output = output[..^3];

        if (output.Length > 0 && !output.EndsWith('\n'))
            output += "\n";

        return output;
    }

    public static string NormalizeLf(string text) => text.Replace("\r\n", "\n").Replace("\r", "\n");
}
