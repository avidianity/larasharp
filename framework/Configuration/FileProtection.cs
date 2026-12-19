using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Larasharp.Framework.Configuration;

internal static class FileProtection
{
    internal static void Check(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
            || !(OperatingSystem.IsWindows() ? OwnerOnly(new FileInfo(path)) : OwnerOnly(path)))
            throw new UnauthorizedAccessException("Configuration must be owner-only.");
    }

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
}
