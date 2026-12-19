using Larasharp.Platform.Configuration;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace Larasharp.Host.Bootstrap;

internal static class EnvironmentFile
{
    internal static ApplicationOptions Load(string root) =>
        ApplicationOptions.Load(Path.Combine(root, ".env"));

    internal static void Initialize(string root)
    {
        var template = File.ReadAllText(Path.Combine(root, ".env.example"));
        var content = template.Replace("FILESYSTEM_KEY=change-me",
            "FILESYSTEM_KEY=" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), StringComparison.Ordinal);
        var path = Path.Combine(root, ".env");
        using var stream = OperatingSystem.IsWindows() ? CreateWindows(path) : new FileStream(path,
            new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        using var writer = new StreamWriter(stream);
        writer.Write(content);
    }

    [SupportedOSPlatform("windows")]
    private static FileStream CreateWindows(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var acl = new FileSecurity();
        acl.SetOwner(identity.User!);
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096,
            FileOptions.None, acl);
    }
}
