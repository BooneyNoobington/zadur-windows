using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Zadur.Core.Git;
using Zadur.Core.Model;

namespace Zadur.Core.Crypto;

public sealed record Receipt(string Commit, string Text, List<string> Paths, byte[] Data, byte[] Digest)
{
    public const string Header = "Crea-Receipt 1";
    public const string LegacyHeader = "Stet-Beleg 1";
}

public enum StampKind
{
    Version,
    File
}

public sealed record StampRecord(
    StampKind Kind,
    string Commit,
    string Authority,
    DateTimeOffset Time,
    byte[] Digest,
    byte[] Response,
    string? FileName)
{
    public string Id => $"{Kind}:{Commit}:{Authority}:{Time.ToUnixTimeSeconds()}:{Convert.ToHexString(Digest)}";

    public bool Equals(StampRecord? other) =>
        other is not null &&
        Kind == other.Kind &&
        Commit == other.Commit &&
        Authority == other.Authority &&
        Time.ToUnixTimeSeconds() == other.Time.ToUnixTimeSeconds() &&
        Digest.AsSpan().SequenceEqual(other.Digest) &&
        Response.AsSpan().SequenceEqual(other.Response) &&
        FileName == other.FileName;

    public override int GetHashCode() => HashCode.Combine(Kind, Commit, Authority, Time.ToUnixTimeSeconds(), FileName);

    public TimestampVerification Verify(IReadOnlyList<byte[]>? customAnchors = null) =>
        Rfc3161.Verify(Response, customAnchors);

    internal string ToNoteLine()
    {
        var kindStr = Kind == StampKind.Version ? "version" : "file";
        var authEnc = EncodeToken(Authority);
        var timeStr = Time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var digestHex = Convert.ToHexString(Digest).ToLowerInvariant();
        var b64 = Convert.ToBase64String(Response);
        var baseLine = $"crea-stamp 1 {kindStr} {authEnc} {timeStr} {digestHex} {b64}";
        return string.IsNullOrEmpty(FileName) ? baseLine : $"{baseLine} {EncodeToken(FileName)}";
    }

    internal static StampRecord? ParseNoteLine(string line, string commit)
    {
        var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 7) return null;
        if (parts[0] is not ("crea-stamp" or "stet-stamp") || parts[1] != "1") return null;

        StampKind kind;
        if (parts[2] == "version") kind = StampKind.Version;
        else if (parts[2] == "file") kind = StampKind.File;
        else return null;

        if (!DateTimeOffset.TryParse(parts[4], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time))
            return null;

        try
        {
            var authority = Uri.UnescapeDataString(parts[3]);
            var digest = Convert.FromHexString(parts[5]);
            var response = Convert.FromBase64String(parts[6]);
            var fileName = parts.Length >= 8 ? Uri.UnescapeDataString(parts[7]) : null;
            return new StampRecord(kind, commit, authority, time, digest, response, fileName);
        }
        catch
        {
            return null;
        }
    }

    private static string EncodeToken(string value)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            if ((b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9') ||
                b == '-' || b == '.' || b == '_' || b == '~')
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }
}

public sealed class PendingStamp
{
    public StampKind Kind { get; set; }
    public string Commit { get; set; } = string.Empty;
    public string DigestHex { get; set; } = string.Empty;
    public string? FileName { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public List<string> Done { get; set; } = [];
    public Dictionary<string, int> Failures { get; set; } = new(StringComparer.Ordinal);
}

public sealed class BookStamps(IGitEngine engine, string bookDir, string fallbackName)
{
    public const string NotesRef = "refs/notes/crea-stamps";
    public const string LegacyNotesRef = "refs/notes/stet-stamps";
    public const int MaxAttempts = 20;

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public sealed record ProcessResult(int Added, int Remaining, List<string> Errors);

    private sealed class StampState
    {
        public DateTimeOffset? LastDaily { get; set; }
        public List<PendingStamp> Pending { get; set; } = [];
    }

    public async Task<Receipt> BuildReceiptAsync(string revision, string header = Receipt.Header)
    {
        var commit = await engine.ResolveAsync(revision + "^{commit}")
            ?? throw new TimestampException($"Die Version „{revision}“ existiert nicht.");

        var files = await engine.FilesAtAsync(commit);
        // Sort paths strictly by UTF-8 byte lexicographical order for cross-OS determinism
        var sortedPaths = files.Keys
            .Where(p => !p.Contains('\n'))
            .OrderBy(p => Encoding.UTF8.GetBytes(p), Comparer<byte[]>.Create(CompareBytes))
            .ToList();

        var blobs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var uniqueOids = sortedPaths.Select(p => files[p]).Distinct(StringComparer.Ordinal).ToList();
        for (var i = 0; i < uniqueOids.Count; i += 64)
        {
            var batch = uniqueOids.Skip(i).Take(64).ToList();
            var fetched = await engine.BlobsAsync(batch);
            foreach (var kv in fetched) blobs[kv.Key] = kv.Value;
        }

        var sb = new StringBuilder();
        sb.Append(header).Append('\n');
        sb.Append("Version ").Append(commit).Append("\n\n");
        foreach (var path in sortedPaths)
        {
            var data = blobs.TryGetValue(files[path], out var b) ? b : [];
            var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            sb.Append(hash).Append("  ").Append(path).Append('\n');
        }

        var text = sb.ToString();
        var bytes = Utf8NoBom.GetBytes(text);
        return new Receipt(commit, text, sortedPaths, bytes, SHA256.HashData(bytes));
    }

    public async Task<Dictionary<string, List<StampRecord>>> AllAsync()
    {
        var combined = new Dictionary<string, List<StampRecord>>(StringComparer.Ordinal);
        foreach (var notesRef in new[] { NotesRef, LegacyNotesRef })
        {
            var notes = await engine.NotesInAsync(notesRef);
            foreach (var (commit, text) in notes)
            {
                if (!combined.TryGetValue(commit, out var list))
                {
                    list = [];
                    combined[commit] = list;
                }
                foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var rec = StampRecord.ParseNoteLine(line, commit);
                    if (rec is not null && !list.Contains(rec))
                        list.Add(rec);
                }
            }
        }

        foreach (var list in combined.Values)
            list.Sort((a, b) => a.Time.CompareTo(b.Time));

        return combined;
    }

    public async Task<List<StampRecord>> ForFileAsync(string filePath)
    {
        var digest = SHA256.HashData(await File.ReadAllBytesAsync(filePath));
        var all = await AllAsync();
        return all.Values
            .SelectMany(v => v)
            .Where(s => s.Kind == StampKind.File && s.Digest.AsSpan().SequenceEqual(digest))
            .OrderBy(s => s.Time)
            .ToList();
    }

    public List<PendingStamp> Pending => LoadState().Pending;

    public async Task QueueVersionAsync(string revision, bool daily, DateTimeOffset? now = null)
    {
        var when = now ?? DateTimeOffset.Now;
        if (daily)
        {
            var st = LoadState();
            if (st.LastDaily is not null && st.LastDaily.Value.LocalDateTime.Date == when.LocalDateTime.Date)
                return;
        }

        var receipt = await BuildReceiptAsync(revision);
        var state = LoadState();
        if (daily && state.LastDaily is not null && state.LastDaily.Value.LocalDateTime.Date == when.LocalDateTime.Date)
            return;

        if (!state.Pending.Any(p => p.Kind == StampKind.Version && p.Commit == receipt.Commit))
        {
            state.Pending.Add(new PendingStamp
            {
                Kind = StampKind.Version,
                Commit = receipt.Commit,
                DigestHex = Convert.ToHexString(receipt.Digest).ToLowerInvariant(),
                Created = when
            });
        }
        if (daily) state.LastDaily = when;
        SaveState(state);
    }

    public async Task QueueFileAsync(string filePath, string revision, DateTimeOffset? now = null)
    {
        var commit = await engine.ResolveAsync(revision + "^{commit}")
            ?? throw new TimestampException($"Die Version „{revision}“ existiert nicht.");
        var digest = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(filePath))).ToLowerInvariant();
        var state = LoadState();
        state.Pending.Add(new PendingStamp
        {
            Kind = StampKind.File,
            Commit = commit,
            DigestHex = digest,
            FileName = Path.GetFileName(filePath),
            Created = now ?? DateTimeOffset.Now
        });
        SaveState(state);
    }

    public async Task<ProcessResult> ProcessAsync(
        IReadOnlyList<TimestampAuthority> authorities,
        TimestampClient? client = null,
        CancellationToken ct = default)
    {
        if (authorities.Count == 0)
            return new ProcessResult(0, Pending.Count, []);

        client ??= new TimestampClient();
        var added = 0;
        var errors = new List<string>();
        var snapshotPending = LoadState().Pending.ToList();

        foreach (var item in snapshotPending)
        {
            var digest = Convert.FromHexString(item.DigestHex);
            var newlyObtained = new List<StampRecord>();
            var newlyDone = new List<string>();
            var newlyFailed = new List<string>();

            foreach (var auth in authorities)
            {
                if (item.Done.Contains(auth.Url, StringComparer.Ordinal)) continue;
                if (item.Failures.GetValueOrDefault(auth.Url) >= MaxAttempts) continue;

                try
                {
                    var stamped = await client.StampAsync(digest, auth, ct);
                    newlyObtained.Add(new StampRecord(item.Kind, item.Commit, auth.Name, stamped.Time, digest, stamped.Response, item.FileName));
                    newlyDone.Add(auth.Url);
                }
                catch (Exception ex)
                {
                    newlyFailed.Add(auth.Url);
                    errors.Add($"{auth.Name}: {ex.Message}");
                }
            }

            if (newlyObtained.Count > 0)
            {
                await AppendNotesAsync(item.Commit, newlyObtained);
                added += newlyObtained.Count;
            }

            // Reload state, apply updates, prune completed/exhausted items
            var fresh = LoadState();
            var match = fresh.Pending.FirstOrDefault(p =>
                p.Kind == item.Kind && p.Commit == item.Commit && p.DigestHex == item.DigestHex && p.FileName == item.FileName);
            if (match is not null)
            {
                foreach (var url in newlyDone)
                    if (!match.Done.Contains(url, StringComparer.Ordinal)) match.Done.Add(url);
                foreach (var url in newlyFailed)
                    match.Failures[url] = match.Failures.GetValueOrDefault(url) + 1;

                var allFinished = authorities.All(a =>
                    match.Done.Contains(a.Url, StringComparer.Ordinal) ||
                    match.Failures.GetValueOrDefault(a.Url) >= MaxAttempts);
                if (allFinished)
                    fresh.Pending.Remove(match);
                SaveState(fresh);
            }
        }

        return new ProcessResult(added, LoadState().Pending.Count, errors);
    }

    public async Task WriteVersionFilesAsync(string commit, string destinationDir)
    {
        var files = await engine.FilesAtAsync(commit);
        var paths = files.Keys.OrderBy(p => p, StringComparer.Ordinal).ToList();
        var oids = paths.Select(p => files[p]).Distinct(StringComparer.Ordinal).ToList();
        var blobs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var i = 0; i < oids.Count; i += 64)
        {
            var fetched = await engine.BlobsAsync(oids.Skip(i).Take(64).ToList());
            foreach (var kv in fetched) blobs[kv.Key] = kv.Value;
        }

        var fullRoot = Path.GetFullPath(destinationDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var rel in paths)
        {
            var segments = rel.Split('/');
            if (segments.Any(s => string.IsNullOrEmpty(s) || s is "." or ".."))
                continue;
            var target = Path.GetFullPath(Path.Combine(destinationDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllBytesAsync(target, blobs.TryGetValue(files[rel], out var b) ? b : []);
        }
    }

    private async Task AppendNotesAsync(string commit, List<StampRecord> records)
    {
        var existingNotes = await engine.NotesInAsync(NotesRef);
        var lines = existingNotes.TryGetValue(commit, out var current)
            ? current.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList()
            : [];

        foreach (var rec in records)
        {
            var line = rec.ToNoteLine();
            if (!lines.Contains(line, StringComparer.Ordinal))
                lines.Add(line);
        }

        var text = string.Join("\n", lines) + "\n";
        await engine.SetNoteAsync(text, commit, NotesRef, fallbackName);
    }

    private string StatePath => Path.Combine(bookDir, SceneFile.DeviceFolder, "zadur-stamps.json");
    private string LegacyStatePath => Path.Combine(bookDir, SceneFile.DeviceFolder, "stamps.json");

    private StampState LoadState()
    {
        var path = File.Exists(StatePath) ? StatePath : LegacyStatePath;
        if (!File.Exists(path)) return new StampState();
        try
        {
            return JsonSerializer.Deserialize<StampState>(File.ReadAllText(path, Encoding.UTF8)) ?? new StampState();
        }
        catch
        {
            return new StampState();
        }
    }

    private void SaveState(StampState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(StatePath, json + "\n", Utf8NoBom);
        if (File.Exists(LegacyStatePath))
        {
            try { File.Delete(LegacyStatePath); } catch { /* ignore */ }
        }
    }

    private static int CompareBytes(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        return a.AsSpan().SequenceCompareTo(b.AsSpan());
    }
}
