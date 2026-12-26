using Larasharp.Framework.Console;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Deploys;
using Larasharp.Tests.Integration.Tenancy.Cells.Router;
using Larasharp.Tests.Support.Tenancy;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Deploys;

[Trait("Category", "Integration")]
public sealed class CellSwitchTrafficTests
{
    private const string Old = "old";
    private const string New = "new";
    private const string Header = "X-Process";

    /// <summary>Real clocks, processes and heartbeats. The old web process stops as soon as the command ends.</summary>
    [DatabaseFact]
    public Task NoRequestIsLostWhileACellSwitches() => RoutedCells.RunAsync(
        async (app, cells) =>
        {
            var description = await app.Workspace.RunAsync("cell:describe").ConfigureAwait(false);
            var file = app.Workspace.PathOf("cell.json");
            await File.WriteAllTextAsync(file, description, CellApp.Token).ConfigureAwait(false);
            using var json = JsonDocument.Parse(description);
            var version = Version.Parse(json.RootElement.GetProperty("version").GetString()!);
            // All processes of the test have the version of its assembly, so the cell starts with another version of the same line.
            await app.ExecuteAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"update framework.cells set version_line = '{version.ToString(2)}', version = '{version.ToString(2)}.{version.Build + 1}'")).ConfigureAwait(false);
            app.Set("APP_INSTANCE", "cell-a");
            var next = await StartAsync(app, New).ConfigureAwait(false);
            await using var lifetime = next.ConfigureAwait(false);

            using var end = new CancellationTokenSource();
            var answers = new ConcurrentQueue<string>();
            var clients = Enumerable.Range(0, 4).Select(client => SendUntilAsync(cells, client == 0 ? "/tenant?slow" : "/tenant", answers, end.Token)).ToArray();
            await CellApp.WaitAsync(() => Task.FromResult(answers.Count > 50)).ConfigureAwait(false);
            Assert.Equal([Old], answers.Distinct());

            var (code, output) = await new ControlApp(app, new DeploysPart())
                .RunAsync("cell:switch", "cell-a", $"--version={version}", $"--url={next.Web.Urls.Single()}", $"--description={file}").ConfigureAwait(false);
            Assert.True(code == CommandExitCodes.Success, output);
            await cells.First.Web.StopAsync(CellApp.Token).ConfigureAwait(false);

            var before = answers.Count;
            await CellApp.WaitAsync(() => Task.FromResult(answers.Count > before + 100)).ConfigureAwait(false);
            await end.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(clients).ConfigureAwait(false);
            Assert.Equal([New, Old], answers.Distinct().Order(StringComparer.Ordinal));
            // A request that started before the end of the command can finish after it.
            Assert.All(answers.Skip(before + clients.Length), static answer => Assert.Equal(New, answer));
        },
        static (app, _) =>
        {
            // The clients send as fast as they can, and more than any useful limit allows.
            app.Set("RATE_LIMIT_PER_MINUTE", int.MaxValue.ToString(CultureInfo.InvariantCulture));
            return StartAsync(app, Old);
        });

    /// <summary>Starts a web process that names itself in each answer.</summary>
    private static Task<TenancyWebApp> StartAsync(CellApp app, string name) => TenancyWebApp.StartAsync(app.Workspace, middleware: pipeline =>
    {
        pipeline.Use(async (context, next) =>
        {
            context.Response.Headers[Header] = name;
            if (context.Request.Query.ContainsKey("slow"))
                await Task.Delay(TimeSpan.FromSeconds(2), context.RequestAborted).ConfigureAwait(false);
            await next(context).ConfigureAwait(false);
        });
        pipeline.UseTenancy();
        pipeline.UseCookies();
    });

    private static Task SendUntilAsync(RoutedCells cells, string path, ConcurrentQueue<string> answers, CancellationToken end) => Task.Run(async () =>
    {
        while (!end.IsCancellationRequested)
        {
            using var response = await cells.Router.SendAsync("GET", "aa.example.com", path).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(CellApp.Token).ConfigureAwait(false);
            answers.Enqueue(response.IsSuccessStatusCode && body == "aa:aa" ? response.Headers.GetValues(Header).Single() : $"{(int)response.StatusCode} {body}");
        }
    }, CancellationToken.None);
}
