using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace Zadur.Core.Platform;

public enum ServerProtocol
{
    Ssh,
    Https,
    Http
}

public sealed record ServerEndpoint(
    ServerProtocol Protocol,
    string Host,
    int? Port,
    string? User,
    string Path,
    bool IsUrl)
{
    public static ServerEndpoint? Parse(string address)
    {
        var trimmed = address.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;

        // Explicitly reject Windows drive paths (e.g. C:\repo or C:/repo)
        if (trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
            return null;

        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
                return null;

            ServerProtocol proto;
            switch (uri.Scheme.ToLowerInvariant())
            {
                case "ssh":
                case "git+ssh":
                    proto = ServerProtocol.Ssh;
                    break;
                case "https":
                    proto = ServerProtocol.Https;
                    break;
                case "http":
                    proto = ServerProtocol.Http;
                    break;
                default:
                    return null;
            }

            if (string.IsNullOrEmpty(uri.Host))
                return null;

            string? user = null;
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                var colonIdx = uri.UserInfo.IndexOf(':');
                var rawUser = colonIdx >= 0 ? uri.UserInfo[..colonIdx] : uri.UserInfo;
                var decoded = Uri.UnescapeDataString(rawUser);
                if (!string.IsNullOrEmpty(decoded)) user = decoded;
            }

            var port = uri.IsDefaultPort ? (int?)null : uri.Port;
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            return new ServerEndpoint(proto, uri.Host, port, user, path, IsUrl: true);
        }

        // SCP short form: [user@]host:path (reject leading / or \ or slash before colon)
        if (trimmed.StartsWith('/') || trimmed.StartsWith('\\'))
            return null;
        var colon = trimmed.IndexOf(':');
        if (colon <= 0) return null;

        var dest = trimmed[..colon];
        if (dest.Contains('/') || dest.Contains('\\')) return null;

        var repoPath = trimmed[(colon + 1)..];
        if (string.IsNullOrEmpty(repoPath)) return null;

        var at = dest.IndexOf('@');
        var scpUser = at > 0 ? dest[..at] : null;
        var scpHost = at >= 0 ? dest[(at + 1)..] : dest;
        if (string.IsNullOrEmpty(scpHost)) return null;

        return new ServerEndpoint(ServerProtocol.Ssh, scpHost, null, scpUser, repoPath, IsUrl: false);
    }

    public string AddressWithUser(string newUser)
    {
        var u = newUser.Trim();
        if (!IsUrl)
            return string.IsNullOrEmpty(u) ? $"{Host}:{Path}" : $"{u}@{Host}:{Path}";

        var scheme = Protocol switch
        {
            ServerProtocol.Ssh => "ssh",
            ServerProtocol.Https => "https",
            _ => "http"
        };
        var userPart = string.IsNullOrEmpty(u) ? string.Empty : $"{Uri.EscapeDataString(u)}@";
        var portPart = Port is not null ? $":{Port.Value}" : string.Empty;
        return $"{scheme}://{userPart}{Host}{portPart}{Path}";
    }
}

public sealed record ServerLogin(string User, string Password);

public interface ILoginStore
{
    ServerLogin? GetLogin(ServerEndpoint endpoint);
    void Save(ServerLogin login, ServerEndpoint endpoint);
    void Remove(ServerEndpoint endpoint);
}

public static class ServerLogins
{
    public static ILoginStore Store { get; set; } =
        OperatingSystem.IsWindows() ? new WindowsCredentialStore() : new MemoryLoginStore();
}

public sealed class MemoryLoginStore : ILoginStore
{
    private readonly object _lock = new();
    private readonly Dictionary<string, ServerLogin> _map = new(StringComparer.OrdinalIgnoreCase);

    private static string MakeKey(ServerEndpoint e, string? user) =>
        $"{e.Protocol.ToString().ToLowerInvariant()}://{user ?? ""}@{e.Host}:{e.Port ?? 0}";

    public ServerLogin? GetLogin(ServerEndpoint endpoint)
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(endpoint.User))
                return _map.GetValueOrDefault(MakeKey(endpoint, endpoint.User));

            var prefix = $"{endpoint.Protocol.ToString().ToLowerInvariant()}://";
            var suffix = $"@{endpoint.Host}:{endpoint.Port ?? 0}";
            foreach (var kv in _map)
            {
                if (kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    kv.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            }
            return null;
        }
    }

    public void Save(ServerLogin login, ServerEndpoint endpoint)
    {
        lock (_lock)
            _map[MakeKey(endpoint, login.User)] = login;
    }

    public void Remove(ServerEndpoint endpoint)
    {
        lock (_lock)
        {
            var user = endpoint.User ?? GetLogin(endpoint)?.User;
            if (user is not null)
                _map.Remove(MakeKey(endpoint, user));
        }
    }
}

/// <summary>
/// Native Windows Credential Manager store (Advapi32 CredReadW / CredWriteW / CredDeleteW / CredEnumerateW).
/// Passwords are encrypted by Windows DPAPI per user and never written into any book or .git/config.
/// </summary>
public sealed class WindowsCredentialStore : ILoginStore
{
    private const string Prefix = "Zadur:";
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;

    private static string TargetName(ServerEndpoint e, string user) =>
        $"{Prefix}{e.Protocol.ToString().ToLowerInvariant()}://{user}@{e.Host}:{e.Port ?? 0}";

    public ServerLogin? GetLogin(ServerEndpoint endpoint)
    {
        if (!OperatingSystem.IsWindows()) return null;

        if (!string.IsNullOrEmpty(endpoint.User))
            return ReadTarget(TargetName(endpoint, endpoint.User));

        // Enumerate matching Zadur credentials for this host/protocol/port
        var filter = $"{Prefix}{endpoint.Protocol.ToString().ToLowerInvariant()}://*@{endpoint.Host}:{endpoint.Port ?? 0}";
        if (!CredEnumerateW(filter, 0, out var count, out var ptr) || count == 0)
            return null;

        try
        {
            var firstPtr = Marshal.ReadIntPtr(ptr);
            var cred = Marshal.PtrToStructure<NativeCredential>(firstPtr);
            return ExtractLogin(cred);
        }
        finally
        {
            CredFree(ptr);
        }
    }

    public void Save(ServerLogin login, ServerEndpoint endpoint)
    {
        if (!OperatingSystem.IsWindows()) return;
        var target = TargetName(endpoint, login.User);
        var secretBytes = Encoding.UTF8.GetBytes(login.Password);
        var blobPtr = Marshal.AllocHGlobal(secretBytes.Length);
        try
        {
            Marshal.Copy(secretBytes, 0, blobPtr, secretBytes.Length);
            var cred = new NativeCredential
            {
                Type = CredTypeGeneric,
                TargetName = target,
                Comment = $"Zadur – {endpoint.Host}",
                CredentialBlobSize = (uint)secretBytes.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine,
                UserName = login.User
            };
            if (!CredWriteW(ref cred, 0))
            {
                var err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException($"Windows-Anmeldeinformationsverwaltung hat das Passwort abgelehnt (Fehler {err}).");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(blobPtr);
        }
    }

    public void Remove(ServerEndpoint endpoint)
    {
        if (!OperatingSystem.IsWindows()) return;
        var user = endpoint.User ?? GetLogin(endpoint)?.User;
        if (string.IsNullOrEmpty(user)) return;
        CredDeleteW(TargetName(endpoint, user), CredTypeGeneric, 0);
    }

    private static ServerLogin? ReadTarget(string target)
    {
        if (!CredReadW(target, CredTypeGeneric, 0, out var ptr))
            return null;
        try
        {
            var cred = Marshal.PtrToStructure<NativeCredential>(ptr);
            return ExtractLogin(cred);
        }
        finally
        {
            CredFree(ptr);
        }
    }

    private static ServerLogin? ExtractLogin(NativeCredential cred)
    {
        if (string.IsNullOrEmpty(cred.UserName) || cred.CredentialBlob == IntPtr.Zero)
            return null;
        var bytes = new byte[cred.CredentialBlobSize];
        if (bytes.Length > 0)
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
        return new ServerLogin(cred.UserName, Encoding.UTF8.GetString(bytes));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref NativeCredential credential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredEnumerateW(string filter, uint flags, out uint count, out IntPtr credentials);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}

/// <summary>
/// Ephemeral per-operation Named Pipe server (user-ACL restricted) answering GIT_ASKPASS and SSH_ASKPASS prompts.
/// Passwords never appear on command lines, in files, or in environment variables.
/// </summary>
public sealed class AskpassServer : IDisposable
{
    private readonly string _pipeName = $"zadur-ask-{Guid.NewGuid():N}";
    private readonly string _token = Guid.NewGuid().ToString("N");
    private readonly Func<string, string?> _answer;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loopTask;
    private readonly List<string> _prompts = [];
    private readonly object _lock = new();
    private readonly string _helperPath;

    public IReadOnlyList<string> Prompts
    {
        get { lock (_lock) return [.. _prompts]; }
    }

    public AskpassServer(ServerLogin login)
        : this(prompt => AnswerForLogin(prompt, login))
    {
    }

    public AskpassServer(Func<string, string?> answer)
    {
        _answer = answer;
        _helperPath = Tools.AskpassExecutable
            ?? throw new InvalidOperationException("Zadur.Askpass.exe wurde nicht gefunden.");
        var ready = new ManualResetEventSlim(false);
        _loopTask = Task.Run(() => ServeLoopAsync(ready));
        ready.Wait(TimeSpan.FromSeconds(2));
        ready.Dispose();
    }

    public static string? AnswerForLogin(string prompt, ServerLogin login)
    {
        var lower = prompt.ToLowerInvariant();
        if (lower.Contains("username")) return login.User;
        if (lower.Contains("password")) return login.Password;
        return null;
    }

    public Dictionary<string, string?> EnvironmentVariables => new(StringComparer.Ordinal)
    {
        ["GIT_ASKPASS"] = _helperPath,
        ["SSH_ASKPASS"] = _helperPath,
        ["SSH_ASKPASS_REQUIRE"] = "force",
        ["DISPLAY"] = ":0",
        ["ZADUR_ASKPASS_PIPE"] = _pipeName,
        ["ZADUR_ASKPASS_TOKEN"] = _token,
    };

    private async Task ServeLoopAsync(ManualResetEventSlim? firstReady = null)
    {
        var utf8 = new UTF8Encoding(false);
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                firstReady?.Set();
                firstReady = null;

                await server.WaitForConnectionAsync(_cts.Token);

                using var reader = new StreamReader(server, utf8, leaveOpen: true);
                using var writer = new StreamWriter(server, utf8, leaveOpen: true) { NewLine = "\n", AutoFlush = true };

                var receivedToken = await reader.ReadLineAsync(_cts.Token);
                var prompt = await reader.ReadLineAsync(_cts.Token) ?? string.Empty;

                var reply = string.Empty;
                if (string.Equals(receivedToken, _token, StringComparison.Ordinal))
                {
                    lock (_lock) _prompts.Add(prompt);
                    reply = _answer(prompt) ?? string.Empty;
                }

                await writer.WriteLineAsync(reply);
                await server.FlushAsync(_cts.Token);
                if (OperatingSystem.IsWindows())
                    server.WaitForPipeDrain();
            }
            catch (OperationCanceledException)
            {
                firstReady?.Set();
                break;
            }
            catch
            {
                firstReady?.Set();
                firstReady = null;
                // Ignore transient pipe errors while stopping
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loopTask.Wait(TimeSpan.FromMilliseconds(300)); } catch { /* ignore */ }
        _cts.Dispose();
    }
}
