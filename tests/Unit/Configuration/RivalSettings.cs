using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>Another package that took the same section by mistake.</summary>
internal sealed record RivalSettings : ISettings<RivalSettings>
{
    public static string Section => "Sample";

    public static RivalSettings Read(Env env) => new();
}
