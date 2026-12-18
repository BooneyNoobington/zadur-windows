using Zadur.Core.Crypto;

namespace Zadur.Core.Git;

public sealed record GitCommit(
    string Hash,
    List<string> Parents,
    DateTimeOffset Date,
    string Author,
    string Email,
    string Subject,
    string Body,
    string? Note,
    string? Path)
{
    public const string TrailerPrefix = "Crea-";
    public const string LegacyTrailerPrefix = "Stet-";

    public string ShortHash => Hash.Length >= 7 ? Hash[..7] : Hash;
    public string Message => string.IsNullOrEmpty(Body) ? Subject : $"{Subject}\n\n{Body}";

    public Dictionary<string, string> Trailers
    {
        get
        {
            var crea = new Dictionary<string, string>(StringComparer.Ordinal);
            var legacy = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(Body))
            {
                foreach (var raw in Body.Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.StartsWith(TrailerPrefix, StringComparison.Ordinal))
                    {
                        var colon = line.IndexOf(':');
                        if (colon > TrailerPrefix.Length)
                        {
                            var key = line[TrailerPrefix.Length..colon].Trim();
                            var val = line[(colon + 1)..].Trim();
                            crea[key] = val;
                        }
                    }
                    else if (line.StartsWith(LegacyTrailerPrefix, StringComparison.Ordinal))
                    {
                        var colon = line.IndexOf(':');
                        if (colon > LegacyTrailerPrefix.Length)
                        {
                            var key = line[LegacyTrailerPrefix.Length..colon].Trim();
                            var val = line[(colon + 1)..].Trim();
                            legacy[key] = val;
                        }
                    }
                }
            }

            // Crea- always wins over legacy Stet- regardless of line order
            foreach (var kv in crea)
                legacy[kv.Key] = kv.Value;
            return legacy;
        }
    }
}

public sealed record GitTag(string Name, string Commit, DateTimeOffset Date, string Message)
{
    public string Subject
    {
        get
        {
            var split = Message.Replace("\r\n", "\n").Split("\n\n", 2, StringSplitOptions.None);
            return split[0].Replace("\n", " ").Trim();
        }
    }

    public string? Body
    {
        get
        {
            var split = Message.Replace("\r\n", "\n").Split("\n\n", 2, StringSplitOptions.None);
            if (split.Length < 2) return null;
            var trimmed = split[1].Trim();
            return string.IsNullOrEmpty(trimmed) ? null : trimmed;
        }
    }
}

public interface IGitEngine
{
    Task<string?> ResolveAsync(string revision);
    Task<byte[]?> ShowAsync(string path, string revision);
    Task<List<GitCommit>> LogAsync(IReadOnlyList<string> revisions, string? hiding = null, string? path = null, bool followRenames = true, int? limit = null);
    Task<List<string>> ReferencesUnderAsync(string prefix);
    Task<Dictionary<string, string>> FilesAtAsync(string revision);
    Task<Dictionary<string, byte[]>> BlobsAsync(IReadOnlyList<string> ids);
    Task<bool> IsAncestorAsync(string ancestor, string commit);

    Task<string> WorkingTreeAsync();
    Task<string> CommitTreeAsync(string tree, IReadOnlyList<string> parents, string message, string fallbackName);
    Task SetReferenceAsync(string name, string commit);

    Task<string?> CurrentBranchAsync();
    Task<(int Ahead, int Behind)?> AheadBehindAsync(string revision, string other);
    Task<string?> MergeBaseAsync(string revision, string other);
    Task<string?> BranchDescriptionAsync(string branch);
    Task SetBranchDescriptionAsync(string branch, string text);
    Task CreateBranchAsync(string name, string revision);
    Task RenameBranchAsync(string name, string newName);
    Task SwitchBranchAsync(string branch);
    Task FastForwardAsync(string commit);
    Task<List<GitTag>> TagsUnderAsync(string prefix);
    Task CreateTagAsync(string name, string revision, string message, string fallbackName);

    Task<Dictionary<string, string>> NotesInAsync(string notesRef);
    Task SetNoteAsync(string text, string commit, string notesRef, string fallbackName);
    Task MergeNotesAsync(string otherRef, string intoRef, string fallbackName);
    Task<Dictionary<string, SignatureInfo>> SignaturesOfAsync(IReadOnlyList<string> revisions, IReadOnlyList<SshPublicKey> knownKeys);
}
