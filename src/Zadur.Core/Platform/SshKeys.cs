using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Zadur.Core.Crypto;
using Zadur.Core.Model;

namespace Zadur.Core.Platform;

public sealed class SshKeyException(string message) : Exception(message);

public sealed record SshKey(string PrivateKeyPath, string PublicKey, string Fingerprint)
{
    public string PublicKeyPath => PrivateKeyPath + ".pub";

    public string SshCommand => BuildSshCommand(PrivateKeyPath);

    public static string BuildSshCommand(string privateKeyPath)
    {
        var normalized = privateKeyPath.Replace('\\', '/');
        return $"ssh -i '{normalized}' -o IdentitiesOnly=yes -o IdentityAgent=none";
    }

    public static SshKey Create(string label, string? keysFolder = null)
    {
        var folder = keysFolder ?? AppPaths.KeysFolder;
        Directory.CreateDirectory(folder);
        RestrictDirectoryToCurrentUser(folder);

        var keygen = Tools.SshKeygenExecutable
            ?? throw new SshKeyException("ssh-keygen wurde auf diesem Windows-System nicht gefunden.");

        var fileName = $"{Slug.Make(label)}-{ZadurId.Make()}_ed25519";
        var keyPath = Path.Combine(folder, fileName);
        var host = Environment.MachineName;
        var comment = $"Zadur – {label} – {host}";

        var res = Tools.Run(keygen, ["-q", "-t", "ed25519", "-N", "", "-C", comment, "-f", keyPath]);
        if (res.ExitCode != 0)
            throw new SshKeyException($"Der Schlüssel konnte nicht angelegt werden: {(res.StdErr + res.Text).Trim()}");

        RestrictFileToCurrentUser(keyPath);
        return Load(keyPath);
    }

    public static SshKey Load(string privateKeyPath)
    {
        var pubPath = privateKeyPath + ".pub";
        if (!File.Exists(privateKeyPath) || !File.Exists(pubPath))
            throw new SshKeyException($"Der Schlüssel „{Path.GetFileName(privateKeyPath)}“ fehlt.");

        var pubLine = File.ReadAllText(pubPath, Encoding.UTF8).Trim();
        var parsed = SshPublicKey.Parse(pubLine);
        var fp = parsed?.Fingerprint ?? string.Empty;
        return new SshKey(privateKeyPath, pubLine, fp);
    }

    public void Delete()
    {
        if (File.Exists(PrivateKeyPath)) File.Delete(PrivateKeyPath);
        if (File.Exists(PublicKeyPath)) File.Delete(PublicKeyPath);
    }

    /// <summary>
    /// Security guard for RepositoryGuard: only a plain regular file inside Zadur's own Keys folder is accepted.
    /// </summary>
    public static bool IsOwnKey(string path, string? keysFolder = null)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\'') || path.Contains('\n') || path.Contains('\r'))
            return false;

        try
        {
            var expectedFolder = Path.GetFullPath(keysFolder ?? AppPaths.KeysFolder)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.Equals(parent, expectedFolder, StringComparison.OrdinalIgnoreCase))
                return false;

            var fi = new FileInfo(full);
            return fi.Exists && !fi.Attributes.HasFlag(FileAttributes.ReparsePoint) && !fi.Attributes.HasFlag(FileAttributes.Directory);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsOwnCommand(string command, string? keysFolder = null)
    {
        var parts = command.Split('\'');
        return parts.Length == 3 &&
               IsOwnKey(parts[1], keysFolder) &&
               string.Equals(command, BuildSshCommand(parts[1]), StringComparison.Ordinal);
    }

    private static void RestrictDirectoryToCurrentUser(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var user = WindowsIdentity.GetCurrent().User;
            if (user is null) return;
            var di = new DirectoryInfo(path);
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            sec.AddAccessRule(new FileSystemAccessRule(
                user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
        }
        catch
        {
            // Sandbox or non-NTFS volumes may reject ACL changes
        }
    }

    private static void RestrictFileToCurrentUser(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var user = WindowsIdentity.GetCurrent().User;
            if (user is null) return;
            var fi = new FileInfo(path);
            var sec = new FileSecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            sec.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
            fi.SetAccessControl(sec);
        }
        catch
        {
            // Sandbox or non-NTFS volumes may reject ACL changes
        }
    }
}
