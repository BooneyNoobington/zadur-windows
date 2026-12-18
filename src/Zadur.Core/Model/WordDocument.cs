using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Zadur.Core.Zip;

namespace Zadur.Core.Model;

public sealed class WordDocumentException(string message) : Exception(message);

public static class WordDocument
{
    private const long MaxPartSize = 256L * 1024 * 1024;
    private const int ContextLength = 120;
    private const int WordsAtAPoint = 4;

    public sealed record Found(WordComment Comment, string Before, string After);

    public static List<Found> Comments(string docxPath)
    {
        if (!File.Exists(docxPath))
            throw new WordDocumentException($"Die Datei „{Path.GetFileName(docxPath)}“ wurde nicht gefunden.");

        try
        {
            ZipCheck.Check(docxPath);
        }
        catch (ZipCheckException)
        {
            // Check OLE2 magic (D0 CF 11 E0) -> legacy .doc or password-encrypted .docx
            var magic = new byte[4];
            using (var fs = File.OpenRead(docxPath))
            {
                if (fs.Read(magic, 0, 4) == 4 &&
                    magic[0] == 0xD0 && magic[1] == 0xCF && magic[2] == 0x11 && magic[3] == 0xE0)
                {
                    throw new WordDocumentException(
                        $"„{Path.GetFileName(docxPath)}“ ist eine ältere .doc-Datei oder mit einem Passwort geschützt.");
                }
            }
            throw new WordDocumentException($"„{Path.GetFileName(docxPath)}“ ist keine gültige Word-Datei (.docx).");
        }

        try
        {
            using var archive = ZipFile.OpenRead(docxPath);
            var docPart = ResolveRelationship(archive, "_rels/.rels", "", "officeDocument") ?? "word/document.xml";
            var docDir = GetZipDir(docPart);
            var docFile = GetZipFileName(docPart);
            var docRels = string.IsNullOrEmpty(docDir) ? $"_rels/{docFile}.rels" : $"{docDir}/_rels/{docFile}.rels";
            var commentsPart = ResolveRelationship(archive, docRels, docDir, "comments") ?? "word/comments.xml";

            var commentsXml = ReadEntryBytes(archive, commentsPart);
            if (commentsXml is null)
                return [];

            var commentMap = ParseCommentsXml(commentsXml);
            if (commentMap.Count == 0)
                return [];

            var docXml = ReadEntryBytes(archive, docPart);
            var (bodyText, ranges) = docXml is not null ? ParseDocumentXml(docXml) : (string.Empty, []);

            var results = new List<(int SortPos, int XmlOrder, Found Item)>();
            var order = 0;
            foreach (var (id, (author, text)) in commentMap)
            {
                var cleanText = OneLine(text);
                if (string.IsNullOrEmpty(cleanText))
                    continue;
                var cleanAuthor = OneLine(author);

                if (ranges.TryGetValue(id, out var span))
                {
                    var start = Math.Clamp(span.Start, 0, bodyText.Length);
                    var end = Math.Clamp(span.End, start, bodyText.Length);
                    var rawAnchor = bodyText[start..end];

                    int anchorStart = start, anchorEnd = end;
                    if (string.IsNullOrWhiteSpace(rawAnchor))
                    {
                        (anchorStart, anchorEnd) = GrabWordsAtPoint(bodyText, start);
                        rawAnchor = bodyText[anchorStart..anchorEnd];
                    }

                    var beforeStart = Math.Max(0, anchorStart - ContextLength);
                    var afterEnd = Math.Min(bodyText.Length, anchorEnd + ContextLength);
                    var found = new Found(
                        new WordComment(cleanAuthor, cleanText, OneLine(rawAnchor)),
                        bodyText[beforeStart..anchorStart],
                        bodyText[anchorEnd..afterEnd]);
                    results.Add((anchorStart, order++, found));
                }
                else
                {
                    var found = new Found(new WordComment(cleanAuthor, cleanText, string.Empty), string.Empty, string.Empty);
                    results.Add((int.MaxValue, order++, found));
                }
            }

            return results
                .OrderBy(x => x.SortPos)
                .ThenBy(x => x.XmlOrder)
                .Select(x => x.Item)
                .ToList();
        }
        catch (WordDocumentException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new WordDocumentException($"Die Word-Datei konnte nicht gelesen werden: {ex.Message}");
        }
    }

    private static XmlReader CreateSafeReader(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, // Strict XXE / Billion Laughs protection
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = MaxPartSize
        };
        return XmlReader.Create(stream, settings);
    }

    private static byte[]? ReadEntryBytes(ZipArchive archive, string path)
    {
        var normalized = path.TrimStart('/');
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.TrimStart('/'), normalized, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;
        if (entry.Length > MaxPartSize)
            throw new WordDocumentException("Eine XML-Datei im Word-Dokument ist zu groß.");

        using var ms = new MemoryStream();
        using var stream = entry.Open();
        var buf = new byte[65536];
        long total = 0;
        int read;
        while ((read = stream.Read(buf, 0, buf.Length)) > 0)
        {
            total += read;
            if (total > MaxPartSize)
                throw new WordDocumentException("Eine XML-Datei im Word-Dokument ist zu groß.");
            ms.Write(buf, 0, read);
        }
        return ms.ToArray();
    }

    private static string? ResolveRelationship(ZipArchive archive, string relsPath, string baseDir, string typeSuffix)
    {
        var bytes = ReadEntryBytes(archive, relsPath);
        if (bytes is null) return null;

        using var ms = new MemoryStream(bytes);
        using var reader = CreateSafeReader(ms);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship")
            {
                var mode = reader.GetAttribute("TargetMode");
                if (string.Equals(mode, "External", StringComparison.OrdinalIgnoreCase))
                    continue;
                var type = reader.GetAttribute("Type") ?? string.Empty;
                var target = reader.GetAttribute("Target");
                if (string.IsNullOrEmpty(target)) continue;
                if (type.EndsWith("/" + typeSuffix, StringComparison.OrdinalIgnoreCase))
                    return NormalizeZipPath(baseDir, target);
            }
        }
        return null;
    }

    private static List<(string Id, (string Author, string Text) Value)> ParseCommentsXml(byte[] xmlBytes)
    {
        var list = new List<(string, (string, string))>();
        using var ms = new MemoryStream(xmlBytes);
        using var reader = CreateSafeReader(ms);

        string? currentId = null;
        var currentAuthor = string.Empty;
        var sb = new StringBuilder();
        var inComment = false;
        var inRun = false;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && IsWordNs(reader.NamespaceURI))
            {
                switch (reader.LocalName)
                {
                    case "comment":
                        currentId = GetWordAttr(reader, "id");
                        currentAuthor = GetWordAttr(reader, "author") ?? string.Empty;
                        sb.Clear();
                        inComment = currentId is not null;
                        if (reader.IsEmptyElement && inComment)
                        {
                            list.Add((currentId!, (currentAuthor, string.Empty)));
                            inComment = false;
                        }
                        break;
                    case "r" when inComment:
                        inRun = !reader.IsEmptyElement;
                        break;
                    case "t" or "delText" when inComment:
                        if (!reader.IsEmptyElement)
                            sb.Append(reader.ReadElementContentAsString());
                        break;
                    case "tab" or "br" or "cr" when inComment && inRun:
                        sb.Append(' ');
                        break;
                    case "noBreakHyphen" when inComment:
                        sb.Append('-');
                        break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && IsWordNs(reader.NamespaceURI))
            {
                if (reader.LocalName == "r")
                    inRun = false;
                else if (reader.LocalName == "p" && inComment)
                    sb.Append(' ');
                else if (reader.LocalName == "comment" && inComment)
                {
                    list.Add((currentId!, (currentAuthor, sb.ToString())));
                    inComment = false;
                }
            }
        }

        return list;
    }

    private static (string Body, Dictionary<string, (int Start, int End)> Ranges) ParseDocumentXml(byte[] xmlBytes)
    {
        var body = new StringBuilder();
        var starts = new Dictionary<string, int>(StringComparer.Ordinal);
        var ranges = new Dictionary<string, (int Start, int End)>(StringComparer.Ordinal);

        using var ms = new MemoryStream(xmlBytes);
        using var reader = CreateSafeReader(ms);

        var skipDepth = 0;
        var inRun = false;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                var isWord = IsWordNs(reader.NamespaceURI);
                var isMc = reader.NamespaceURI.Contains("/markup-compatibility/", StringComparison.OrdinalIgnoreCase);

                if ((isWord && reader.LocalName is "ins" or "moveTo") || (isMc && reader.LocalName == "Fallback"))
                {
                    if (!reader.IsEmptyElement)
                        skipDepth++;
                    continue;
                }

                if (skipDepth > 0)
                    continue;

                if (!isWord)
                    continue;

                switch (reader.LocalName)
                {
                    case "commentRangeStart":
                    {
                        var id = GetWordAttr(reader, "id");
                        if (id is not null && !starts.ContainsKey(id))
                            starts[id] = body.Length;
                        break;
                    }
                    case "commentRangeEnd":
                    {
                        var id = GetWordAttr(reader, "id");
                        if (id is not null && starts.TryGetValue(id, out var st))
                            ranges[id] = (st, body.Length);
                        break;
                    }
                    case "commentReference":
                    {
                        var id = GetWordAttr(reader, "id");
                        if (id is not null && !ranges.ContainsKey(id))
                        {
                            var st = starts.TryGetValue(id, out var s) ? s : body.Length;
                            ranges[id] = (st, body.Length);
                        }
                        break;
                    }
                    case "r":
                        inRun = !reader.IsEmptyElement;
                        break;
                    case "t" or "delText":
                        if (!reader.IsEmptyElement)
                            body.Append(reader.ReadElementContentAsString());
                        break;
                    case "tab" or "br" or "cr" when inRun:
                        body.Append(' ');
                        break;
                    case "noBreakHyphen":
                        body.Append('-');
                        break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                var isWord = IsWordNs(reader.NamespaceURI);
                var isMc = reader.NamespaceURI.Contains("/markup-compatibility/", StringComparison.OrdinalIgnoreCase);

                if ((isWord && reader.LocalName is "ins" or "moveTo") || (isMc && reader.LocalName == "Fallback"))
                {
                    if (skipDepth > 0) skipDepth--;
                    continue;
                }

                if (skipDepth > 0 || !isWord)
                    continue;

                if (reader.LocalName == "r")
                    inRun = false;
                else if (reader.LocalName == "p")
                    body.Append('\n');
            }
        }

        // Handle unclosed commentRangeStart entries
        foreach (var (id, st) in starts)
        {
            if (!ranges.ContainsKey(id))
                ranges[id] = (st, st);
        }

        return (body.ToString(), ranges);
    }

    private static (int Start, int End) GrabWordsAtPoint(string text, int point)
    {
        var lineStart = text.LastIndexOf('\n', Math.Max(0, point - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        var lineEnd = text.IndexOf('\n', point);
        if (lineEnd < 0) lineEnd = text.Length;

        var beforeMatches = Regex.Matches(text[lineStart..point], @"\S+");
        if (beforeMatches.Count > 0)
        {
            var first = beforeMatches[Math.Max(0, beforeMatches.Count - WordsAtAPoint)];
            var last = beforeMatches[^1];
            return (lineStart + first.Index, lineStart + last.Index + last.Length);
        }

        var afterMatches = Regex.Matches(text[point..lineEnd], @"\S+");
        if (afterMatches.Count > 0)
        {
            var first = afterMatches[0];
            var last = afterMatches[Math.Min(afterMatches.Count - 1, WordsAtAPoint - 1)];
            return (point + first.Index, point + last.Index + last.Length);
        }

        return (point, point);
    }

    private static bool IsWordNs(string ns) =>
        ns.Contains("/wordprocessingml/", StringComparison.OrdinalIgnoreCase);

    private static string? GetWordAttr(XmlReader reader, string localName)
    {
        if (!reader.HasAttributes) return null;
        for (var i = 0; i < reader.AttributeCount; i++)
        {
            reader.MoveToAttribute(i);
            if (reader.LocalName == localName)
            {
                var val = reader.Value;
                reader.MoveToElement();
                return val;
            }
        }
        reader.MoveToElement();
        return null;
    }

    private static string GetZipDir(string path)
    {
        var idx = path.LastIndexOf('/');
        return idx < 0 ? string.Empty : path[..idx];
    }

    private static string GetZipFileName(string path)
    {
        var idx = path.LastIndexOf('/');
        return idx < 0 ? path : path[(idx + 1)..];
    }

    private static string NormalizeZipPath(string baseDir, string target)
    {
        var combined = target.StartsWith('/')
            ? target.TrimStart('/')
            : string.IsNullOrEmpty(baseDir) ? target : $"{baseDir}/{target}";

        var stack = new Stack<string>();
        foreach (var part in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == ".." && stack.Count > 0) { stack.Pop(); continue; }
            stack.Push(part);
        }
        return string.Join("/", stack.Reverse());
    }

    private static string OneLine(string s) =>
        Regex.Replace(s.Trim(), @"\s+", " ");
}
