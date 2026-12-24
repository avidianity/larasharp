using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Larasharp.Framework.Configuration;

public static class FileProtection
{
    public static void Check(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
            || !(OperatingSystem.IsWindows() ? OwnerOnly(new FileInfo(path)) : OwnerOnly(path)))
            throw new UnauthorizedAccessException("Configuration must be owner-only.");
    }

    public static void WriteOwnerOnly(string path, string content, bool overwrite = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);
        var bytes = Encoding.UTF8.GetBytes(content);
        try
        {
            WriteBytesOwnerOnly(path, bytes, overwrite, checkExisting: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static void WriteBytesOwnerOnly(
        string path,
        ReadOnlySpan<byte> content,
        bool overwrite = false,
        bool checkExisting = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (File.Exists(path))
        {
            if (!overwrite)
                throw new IOException($"File already exists: {Path.GetFileName(path)}");
            if (checkExisting)
                Check(path);
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var moved = false;
        try
        {
            using (var stream = CreateOwnerOnlyStream(tempPath))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, path, overwrite);
            moved = true;
        }
        finally
        {
            if (!moved && File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static FileStream CreateOwnerOnlyStream(string path) => OperatingSystem.IsWindows()
        ? CreateWindows(path)
        : new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });

    [UnsupportedOSPlatform("windows")]
    private static bool OwnerOnly(string path)
    {
        const UnixFileMode allowed = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var mode = File.GetUnixFileMode(path);
        return (mode & ~allowed) == 0 && mode.HasFlag(UnixFileMode.UserRead);
    }

    [SupportedOSPlatform("windows")]
    private static bool OwnerOnly(FileInfo file)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var acl = file.GetAccessControl();
        var owner = acl.GetOwner(typeof(SecurityIdentifier));
        return owner is not null && owner.Equals(identity.User)
            && acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .All(rule => rule.AccessControlType == AccessControlType.Deny || rule.IdentityReference.Equals(owner));
    }

    [SupportedOSPlatform("windows")]
    private static FileStream CreateWindows(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var acl = new FileSecurity();
        acl.SetOwner(identity.User!);
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, acl);
    }
}
