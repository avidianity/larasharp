using Larasharp.Framework.Testing.Runner.Tia;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerFixture")]
public sealed class TiaKestrelEndToEndTests
{
    [Fact]
    public async Task LoopbackKestrelAttributesParallelControllersMiddlewareFiltersAndScopedServicesWithoutOtelOrKeepAliveLeak()
    {
        var env = new Dictionary<string, string?>(RunnerFixtureHarness.NoCiEnvironment, StringComparer.Ordinal)
        {
            ["OTEL_ENABLED"] = "false",
        };
        using var workspace = RunnerFixtureHarness.CreateAppTestWorkspace();
        WriteWebApp(workspace.AppDir, orderTag: "v1", middlewareTag: "m1");
        WriteFeatureTests(workspace.TestDir, workspace.AppDir, workspace.MarkerDir);

        var build = await RunnerFixtureHarness.RunDotnetAsync(workspace.TestDir, env, "build", "-c", "Debug", "-v", "q");
        Assert.True(build.ExitCode == 0, build.Output);

        // 1. Cold full run over real loopback Kestrel TCP with OTEL_ENABLED=false.
        var cold = await RunnerFixtureHarness.RunDotnetAsync(workspace.TestDir, env, "run", "-c", "Debug", "--no-build");
        Assert.True(cold.ExitCode == 0, cold.Output);

        var snapshot = new TiaStore(workspace.Root).LoadSnapshot();
            var middlewareId = snapshot.FilesByPath["app/AuditMiddleware.cs"].Id;
            var filterId = snapshot.FilesByPath["app/OrderFilter.cs"].Id;
            var repoId = snapshot.FilesByPath["app/OrderRepository.cs"].Id;
            var ordersId = snapshot.FilesByPath["app/OrdersEndpoint.cs"].Id;
            var invoicesId = snapshot.FilesByPath["app/InvoicesEndpoint.cs"].Id;

            var ordersTest = Assert.Single(snapshot.TestsByUniqueId.Values, static t => t.DisplayName.Contains("OrdersEndpointWorks", StringComparison.Ordinal));
            var invoicesTest = Assert.Single(snapshot.TestsByUniqueId.Values, static t => t.DisplayName.Contains("InvoicesEndpointWorks", StringComparison.Ordinal));

            // Orders test touched middleware, filter, scoped repo, and OrdersEndpoint - NOT InvoicesEndpoint!
            Assert.True(TiaBitset.HasBit(ordersTest.TouchedFiles, middlewareId));
            Assert.True(TiaBitset.HasBit(ordersTest.TouchedFiles, filterId));
            Assert.True(TiaBitset.HasBit(ordersTest.TouchedFiles, repoId));
            Assert.True(TiaBitset.HasBit(ordersTest.TouchedFiles, ordersId));
            Assert.False(TiaBitset.HasBit(ordersTest.TouchedFiles, invoicesId));

            // Invoices test touched middleware and InvoicesEndpoint - NOT OrdersEndpoint, filter, or scoped repo!
            Assert.True(TiaBitset.HasBit(invoicesTest.TouchedFiles, middlewareId));
            Assert.True(TiaBitset.HasBit(invoicesTest.TouchedFiles, invoicesId));
            Assert.False(TiaBitset.HasBit(invoicesTest.TouchedFiles, ordersId));
            Assert.False(TiaBitset.HasBit(invoicesTest.TouchedFiles, filterId));
            Assert.False(TiaBitset.HasBit(invoicesTest.TouchedFiles, repoId));

            // 2. Edit OrdersEndpoint.cs -> --affected executes ONLY OrdersFeatureTests; InvoicesFeatureTests replays!
            workspace.ClearMarkers();
            WriteWebApp(workspace.AppDir, orderTag: "v2", middlewareTag: "m1");
            var rebuild1 = await RunnerFixtureHarness.RunDotnetAsync(workspace.TestDir, env, "build", "-c", "Debug", "--no-restore", "-v", "q");
            Assert.True(rebuild1.ExitCode == 0, rebuild1.Output);

            var ordersOnly = await RunnerFixtureHarness.RunDotnetAsync(workspace.TestDir, env, "run", "-c", "Debug", "--no-build", "--", "--affected");
            Assert.True(ordersOnly.ExitCode == 0, ordersOnly.Output);
            Assert.Contains("Larasharp TIA: executed 1, replayed 1 passed, total 2", ordersOnly.Output, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(workspace.MarkerDir, "orders-ran.txt")));
            Assert.False(File.Exists(Path.Combine(workspace.MarkerDir, "invoices-ran.txt")));

            // 3. Edit AuditMiddleware.cs -> --affected executes BOTH feature tests!
            workspace.ClearMarkers();
            WriteWebApp(workspace.AppDir, orderTag: "v2", middlewareTag: "m2");
            var rebuild2 = await RunnerFixtureHarness.RunDotnetAsync(workspace.TestDir, env, "build", "-c", "Debug", "--no-restore", "-v", "q");
            Assert.True(rebuild2.ExitCode == 0, rebuild2.Output);

            var bothTests = await RunnerFixtureHarness.RunDotnetAsync(workspace.TestDir, env, "run", "-c", "Debug", "--no-build", "--", "--affected");
            Assert.True(bothTests.ExitCode == 0, bothTests.Output);
            Assert.Contains("Larasharp TIA: executed 2, replayed 0 passed, total 2", bothTests.Output, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(workspace.MarkerDir, "orders-ran.txt")));
            Assert.True(File.Exists(Path.Combine(workspace.MarkerDir, "invoices-ran.txt")));
    }

    private static void WriteWebApp(string appDir, string orderTag, string middlewareTag)
    {
        File.WriteAllText(
            Path.Combine(appDir, "SampleWeb.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
              </PropertyGroup>
              <ItemGroup>
                <FrameworkReference Include="Microsoft.AspNetCore.App" />
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(
            Path.Combine(appDir, "AuditMiddleware.cs"),
            $$"""
            using Microsoft.AspNetCore.Http;
            namespace SampleWeb;
            public sealed class AuditMiddleware(RequestDelegate next)
            {
                public async Task InvokeAsync(HttpContext context)
                {
                    context.Response.Headers["X-Audit"] = "{{middlewareTag}}";
                    await next(context);
                }
            }
            """);

        File.WriteAllText(
            Path.Combine(appDir, "OrderFilter.cs"),
            """
            using Microsoft.AspNetCore.Http;
            namespace SampleWeb;
            public sealed class OrderFilter : IEndpointFilter
            {
                public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
                    next(context);
            }
            """);

        File.WriteAllText(
            Path.Combine(appDir, "OrderRepository.cs"),
            """
            namespace SampleWeb;
            public sealed class OrderRepository
            {
                public async Task<string> FindOrderAsync()
                {
                    await Task.Delay(5);
                    return "order-42";
                }
            }
            """);

        File.WriteAllText(
            Path.Combine(appDir, "OrdersEndpoint.cs"),
            $$"""
            using Microsoft.AspNetCore.Http;
            namespace SampleWeb;
            public static class OrdersEndpoint
            {
                public static async Task<string> HandleAsync(HttpContext ctx, OrderRepository repo)
                {
                    var order = await repo.FindOrderAsync();
                    var tp = ctx.Request.Headers["traceparent"].ToString();
                    var bg = ctx.Request.Headers["baggage"].ToString();
                    return $"{order}:{{orderTag}}|{tp}|{bg}";
                }
            }
            """);

        File.WriteAllText(
            Path.Combine(appDir, "InvoicesEndpoint.cs"),
            """
            using Microsoft.AspNetCore.Http;
            namespace SampleWeb;
            public static class InvoicesEndpoint
            {
                public static async Task<string> HandleAsync(HttpContext ctx)
                {
                    await Task.Delay(5);
                    var tp = ctx.Request.Headers["traceparent"].ToString();
                    return $"invoice-99|{tp}";
                }
            }
            """);

        File.WriteAllText(
            Path.Combine(appDir, "WebHostFactory.cs"),
            """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Hosting;
            using Microsoft.AspNetCore.Hosting.Server;
            using Microsoft.AspNetCore.Hosting.Server.Features;
            using Microsoft.AspNetCore.Http;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Logging;
            namespace SampleWeb;
            public static class WebHostFactory
            {
                private static readonly Lazy<Task<(WebApplication App, HttpClient Client)>> Shared = new(StartSharedAsync);

                public static Task<(WebApplication App, HttpClient Client)> GetSharedAsync() => Shared.Value;

                private static async Task<(WebApplication App, HttpClient Client)> StartSharedAsync()
                {
                    var builder = WebApplication.CreateSlimBuilder();
                    builder.Logging.ClearProviders();
                    builder.WebHost.UseUrls("http://127.0.0.1:0");
                    builder.Services.AddScoped<OrderRepository>();
                    var app = builder.Build();
                    app.UseMiddleware<AuditMiddleware>();
                    app.MapGet("/orders", OrdersEndpoint.HandleAsync).AddEndpointFilter<OrderFilter>();
                    app.MapGet("/invoices", (Func<HttpContext, Task<string>>)InvoicesEndpoint.HandleAsync);
                    await app.StartAsync();
                    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
                    var handler = new SocketsHttpHandler { MaxConnectionsPerServer = 1 };
                    var client = new HttpClient(handler) { BaseAddress = new Uri(address) };
                    return (app, client);
                }
            }
            """);
    }

    private static void WriteFeatureTests(string testDir, string appDir, string markerDir)
    {
        RunnerFixtureHarness.WriteProject(testDir, extraProjectReference: Path.Combine(appDir, "SampleWeb.csproj"));
        var escapedMarkers = markerDir.Replace("\\", "\\\\", StringComparison.Ordinal);

        File.WriteAllText(
            Path.Combine(testDir, "FeatureTests.cs"),
            $$"""
            using SampleWeb;
            using Xunit;

            public sealed class OrdersFeatureTests
            {
                [Fact]
                public async Task OrdersEndpointWorks()
                {
                    File.WriteAllText("{{escapedMarkers}}/orders-ran.txt", "1");
                    var (_, client) = await WebHostFactory.GetSharedAsync();

                    const string traceparent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";
                    const string baggage = "user=alice";

                    // Send multiple sequential keep-alive requests over the single pooled HTTP/1.1 connection.
                    for (var i = 0; i < 3; i++)
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, "/orders");
                        req.Headers.TryAddWithoutValidation("traceparent", traceparent);
                        req.Headers.TryAddWithoutValidation("baggage", baggage);
                        using var res = await client.SendAsync(req);
                        res.EnsureSuccessStatusCode();
                        var body = await res.Content.ReadAsStringAsync();
                        Assert.Contains("order-42:", body, StringComparison.Ordinal);
                        Assert.Contains(traceparent, body, StringComparison.Ordinal);
                        Assert.Contains(baggage, body, StringComparison.Ordinal);
                    }
                }
            }

            public sealed class InvoicesFeatureTests
            {
                [Fact]
                public async Task InvoicesEndpointWorks()
                {
                    File.WriteAllText("{{escapedMarkers}}/invoices-ran.txt", "1");
                    var (_, client) = await WebHostFactory.GetSharedAsync();

                    const string traceparent = "00-11111111111111111111111111111111-2222222222222222-01";
                    for (var i = 0; i < 3; i++)
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, "/invoices");
                        req.Headers.TryAddWithoutValidation("traceparent", traceparent);
                        using var res = await client.SendAsync(req);
                        res.EnsureSuccessStatusCode();
                        var body = await res.Content.ReadAsStringAsync();
                        Assert.Contains("invoice-99|", body, StringComparison.Ordinal);
                        Assert.Contains(traceparent, body, StringComparison.Ordinal);
                    }
                }
            }
            """);
    }
}
