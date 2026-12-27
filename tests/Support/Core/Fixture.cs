using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Support;

namespace Larasharp.Tests.Support.Core;

internal sealed class Fixture : IDisposable
{
    private readonly TempWorkspace workspace = new("core test ");
    internal string Root => workspace.Root;
    internal string PathName => workspace.PathOf(".env");
    internal Clock Clock { get; } = new();
    internal LogFiles Files { get; }
    internal ApplicationOptions Config { get; }
    internal LogOptions LogOptions => Config.Settings.Get<LogOptions>();

    internal Fixture()
    {
        Files = new LogFiles(Root, Clock);
        Clock.Freeze(new DateTimeOffset(2031, 2, 3, 1, 59, 59, TimeSpan.FromHours(2)));
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, ".env.example")))
            root = root.Parent;
        workspace.WriteOwnerOnly(".env", File.ReadAllText(Path.Combine(root!.FullName, ".env.example")));
        Config = ApplicationOptions.Load(PathName);
    }

    internal Log CreateLog() => new(Config.Settings.Get<LogOptions>(), Clock, Files, new("request", "build", "client", "caller"));

    public void Dispose()
    {
        Files.Dispose();
        workspace.Dispose();
    }
}
