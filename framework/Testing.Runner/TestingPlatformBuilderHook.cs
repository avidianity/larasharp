#pragma warning disable TPEXP // Microsoft.Testing.Platform configuration sources are marked experimental in 2.5.3 and required to register the zero-test exit code provider.

using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Mtp;
using Microsoft.Testing.Platform.Builder;

namespace Larasharp.Framework.Testing.Runner;

/// <summary>Registers Larasharp Test Impact Analysis and sharding extensions with Microsoft.Testing.Platform.</summary>
public static class TestingPlatformBuilderHook
{
    /// <summary>Adds CLI option providers, exit-code configuration, and test-session lifecycle hooks to the platform builder.</summary>
    public static void AddExtensions(ITestApplicationBuilder builder, string[] args)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(args);

        builder.CommandLine.AddProvider(static () => new ImpactCommandLineOptionsProvider());
        builder.Configuration.AddConfigurationSource(static () => new ZeroTestsExitCodeConfigSource());
        builder.TestHost.AddTestSessionLifetimeHandler(static services => new ImpactSessionLifetimeHandler(services));
    }
}
