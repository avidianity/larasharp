using Larasharp.Framework.Authorization;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Support;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Larasharp.Tests.Support.Core;

internal sealed class Fixture : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("core test ");
    internal string Root => directory.FullName;
    internal string PathName => Path.Combine(Root, ".env");
    internal Clock Clock { get; } = new();
    internal LogFiles Files { get; }
    internal ApplicationOptions Config { get; }

    internal Fixture()
    {
        Files = new LogFiles(Root, Clock);
        Clock.Freeze(new DateTimeOffset(2031, 2, 3, 1, 59, 59, TimeSpan.FromHours(2)));
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, ".env.example")))
            root = root.Parent;
        File.Copy(Path.Combine(root!.FullName, ".env.example"), PathName);
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var acl = new FileSecurity();
            acl.SetOwner(identity.User!);
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(PathName).SetAccessControl(acl);
        }
        else
        {
            File.SetUnixFileMode(PathName, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        Config = ApplicationOptions.Load(PathName);
    }

    internal Log CreateLog() => new(Config.Log, Clock, Files, new("request", "build", "client", new Actor("caller")));

    public void Dispose()
    {
        Files.Dispose();
        directory.Delete(true);
    }
}
