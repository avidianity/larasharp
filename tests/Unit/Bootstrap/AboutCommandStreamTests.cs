using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Bootstrap;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

[Collection(ConsoleStreamsGroup.Name)]
public sealed class AboutCommandStreamTests : IDisposable
{
    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("about streams ");

    public void Dispose() => workspace.Delete(true);

    [Fact]
    public async Task LogsAndConsoleOutputOfTheApplicationGoToStandardError()
    {
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal) { ["MAINTENANCE_DRIVER"] = "cache", ["CACHE_STORE"] = "loud" });
        using var output = new StringWriter();
        using var error = new StringWriter();
        var (standardOutput, standardError) = (System.Console.Out, System.Console.Error);
        System.Console.SetOut(output);
        System.Console.SetError(error);
        var (writer, exit) = (System.Console.Out, -1);
        try
        {
            exit = await ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithProviders(static () => [new LoudProvider()])
                .CreateConsole(workspace.FullName)
                .RunAsync(["about", "--json"], writer, System.Console.Error, input: null, TestContext.Current.CancellationToken);
            Assert.Same(writer, System.Console.Out);
        }
        finally
        {
            System.Console.SetOut(standardOutput);
            System.Console.SetError(standardError);
        }

        Assert.Equal(0, exit);
        using var result = JsonDocument.Parse(output.ToString());
        Assert.Equal("up", result.RootElement.GetProperty("environment").GetProperty("maintenance").GetString());
        Assert.Contains(LoudCache.Line, error.ToString(), StringComparison.Ordinal);
        Assert.Contains(LoudCache.Entry, error.ToString(), StringComparison.Ordinal);
    }

    private sealed class LoudProvider : IServiceProviderModule
    {
        public void Register(IServiceCollection services) =>
            services.AddKeyedSingleton<ICacheDriver>("loud", static (provider, _) => new LoudCache(provider.GetRequiredService<ILoggerFactory>()));
    }

    private sealed class LoudCache(ILoggerFactory loggers) : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Process;
        internal static string Line => "a line of the application";
        internal static string Entry => "a log entry of the application";

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            System.Console.WriteLine(Line);
            loggers.CreateLogger<LoudCache>().Log(LogLevel.Warning, default, Entry, null, static (text, _) => text);
            return Task.FromResult<CacheEntry?>(null);
        }
    }
}
