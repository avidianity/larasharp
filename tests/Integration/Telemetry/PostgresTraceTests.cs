using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Telemetry;
using Larasharp.Tests.Integration.Database;
using Larasharp.Tests.Support.Core;
using Microsoft.AspNetCore.Hosting;
using Npgsql;
using OpenTelemetry.Exporter;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Integration.Telemetry;

/// <summary>The PostgreSQL package registers the source of its library, so a trace also has the span of the database.</summary>
public sealed class PostgresTraceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public async Task AQueryOfAnApplicationGivesADatabaseSpan()
    {
        var traces = new ConcurrentQueue<string>();
        await using var collector = CreateCollector(traces);
        await collector.StartAsync(Token).ConfigureAwait(true);
        using var workspace = new TempWorkspace();
        workspace.WriteOwnerOnly(".env", ReadSettings(collector.Urls.Single()));
        var definition = ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(Packages.All).WithProviders(static () => [new HttpExport()]);

        await ConsoleHost.RunAsync(definition, workspace.Root, async (services, token) =>
            Assert.Equal(42, await services.GetRequiredService<IDatabaseConnection>()
                .ScalarAsync<int>(SqlQuery.Raw("select 41 + 1 as traced_answer"), token).ConfigureAwait(false)), Token).ConfigureAwait(true);

        // The name of the source and the text of the query both come from the library. The span of the framework has neither.
        Assert.Contains(traces, static trace => trace.Contains("Npgsql", StringComparison.Ordinal) && trace.Contains("traced_answer", StringComparison.Ordinal));
        Assert.Contains(traces, static trace => trace.Contains("Larasharp.Database", StringComparison.Ordinal));
    }

    private static string ReadSettings(string collector)
    {
        var database = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!);
        return File.ReadAllText(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), ".env.example")) + $"""


            APP_ENV=testing
            QUEUE_CONNECTION=sync
            CACHE_STORE=array
            LOG_CHANNEL=null
            DB_CONNECTION=pgsql
            DB_HOST={database.Host}
            DB_PORT={database.Port}
            DB_DATABASE={database.Database}
            DB_USERNAME={database.Username}
            DB_PASSWORD={database.Password}
            OTEL_ENABLED=true
            OTEL_EXPORTER_OTLP_ENDPOINT={collector}

            """;
    }

    private static WebApplication CreateCollector(ConcurrentQueue<string> traces)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(static server => server.Listen(IPAddress.Loopback, 0));
        var collector = builder.Build();
        collector.Run(async context =>
        {
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, context.RequestAborted).ConfigureAwait(false);
            if (context.Request.Path == "/v1/traces")
                traces.Enqueue(Encoding.UTF8.GetString(body.ToArray()));
        });
        return collector;
    }

    private sealed class HttpExport : IServiceProviderModule
    {
        public void Register(IServiceCollection services) =>
            services.AddSingleton(new TelemetrySettings { Protocol = OtlpExportProtocol.HttpProtobuf });
    }
}
