using Xunit.Sdk;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Xunit;

internal sealed class ImpactTestAssemblyRunner : XunitTestAssemblyRunner
{
    private static readonly ImpactTestAssemblyRunner Runner = new();

    internal static async ValueTask RunCasesAsync(
        IXunitTestAssembly testAssembly,
        IReadOnlyCollection<IXunitTestCase> testCases,
        IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken) =>
        _ = await Runner.Run(testAssembly, testCases, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);

    internal static async ValueTask RunEmptyAsync(
        IXunitTestAssembly testAssembly,
        IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken) =>
        _ = await Runner.Run(testAssembly, [], executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
}
