using Larasharp.Tests.Integration.MultiServer;
using Larasharp.Tests.Integration.Releases;

namespace Larasharp.Tests.Integration;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["--claim", var dialect])
            return await Queue.DatabaseQueueContractTests.WorkerAsync(dialect).ConfigureAwait(false);

        if (args.Length > 0 && string.Equals(args[0], "--cluster-node", StringComparison.Ordinal))
            return await ClusterNodeRunner.RunAsync(args[1..]).ConfigureAwait(false);

        if (args.Length > 0 && string.Equals(args[0], ReleaseRunner.Argument, StringComparison.Ordinal))
            return await ReleaseRunner.RunAsync(args[1..]).ConfigureAwait(false);

        if (args.Length > 0 && string.Equals(args[0], ControlRunner.Argument, StringComparison.Ordinal))
            return await ControlRunner.RunAsync(args[1..]).ConfigureAwait(false);

        if (args.Any(static arg => arg is "--server" or "--internal-msbuild-node"))
            return await global::Xunit.MicrosoftTestingPlatform.TestPlatformTestFramework.RunAsync(args, SelfRegisteredExtensions.AddSelfRegisteredExtensions).ConfigureAwait(false);

        return await global::Xunit.Runner.InProc.SystemConsole.ConsoleRunner.Run(args).ConfigureAwait(false);
    }
}
