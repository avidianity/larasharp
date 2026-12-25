using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>The settings of an imaginary package.</summary>
internal sealed record SampleSettings(string Host, int Port, Secret? Password) : ISettings<SampleSettings>
{
    public static string Section => "sample";

    public static SampleSettings Read(Env env) =>
        new(env.String("SAMPLE_HOST", ""), env.Int("SAMPLE_PORT", 1), env.OptionalSecret("SAMPLE_LOGIN"));

    public void Check(IServiceProvider services) => services.CheckDriver<Uri>("CACHE_STORE", Host);
}
