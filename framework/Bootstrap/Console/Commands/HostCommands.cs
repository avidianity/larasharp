using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Data.Common;
using Microsoft.Extensions.Logging.Console;
using Larasharp.Framework.Console;
using Larasharp.Framework.OpenApi;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

internal sealed class HostCommands(ApplicationDefinition definition, string root)
{
    internal async Task<int> Serve(ConsoleContext context)
    {
        var urls = context.Arguments.Get("urls");
        // The command prints startup failures. Keep the health checks visible and avoid the host's duplicate stack trace.
        var started = false;
        var setup = new ApplicationBuilderOptions
        {
            Services = services => services
                .PostConfigure<LoggerFilterOptions>(options =>
                    options.Rules.Add(new LoggerFilterRule(typeof(ConsoleLoggerProvider).FullName,
                        "Microsoft.Extensions.Hosting.Internal.Host", options.MinLevel, (_, _, _) => started)))
                .PostConfigure<HealthCheckServiceOptions>(options =>
                {
                    foreach (var check in options.Registrations.Where(check => check.Name is "cache" or "database"))
                    {
                        var create = check.Factory;
                        check.Factory = provider => started ? create(provider) : new StartupCheck(create(provider));
                    }
                }),
        };
        var app = definition.CreateWeb(urls is null ? [] : ["--urls", urls], setup, root);
        await using var lifetime = app.ConfigureAwait(false);
        try
        {
            await app.StartAsync(context.CancellationToken).ConfigureAwait(false);
            started = true;
            await app.WaitForShutdownAsync(context.CancellationToken).ConfigureAwait(false);
            return CommandExitCodes.Success;
        }
        catch (Exception error) when (CommandFailure.ShouldHandle(error, context.CancellationToken))
        {
            throw await CommandFailure.ReportAsync(error, app.Services).ConfigureAwait(false);
        }
    }

    private sealed class StartupCheck(IHealthCheck check) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                var result = await check.CheckHealthAsync(context, cancellationToken).ConfigureAwait(false);
                return result.Exception is DbException error && IsLoginFailure(error)
                    ? HealthCheckResult.Unhealthy(result.Description)
                    : result;
            }
            catch (DbException error) when (IsLoginFailure(error))
            {
                return HealthCheckResult.Unhealthy("The server refused the login. Check DB_USERNAME and DB_PASSWORD.");
            }
        }

        private static bool IsLoginFailure(DbException error) => error.SqlState?.StartsWith("28", StringComparison.Ordinal) == true;
    }

    internal Task<int> Generate(ConsoleContext context) =>
        RunContract([ContractCommand.Generate, Snapshot(context.Arguments.Get("file"))], context);

    internal Task<int> Check(ConsoleContext context)
    {
        List<string> command = [ContractCommand.Check, "--snapshot", Snapshot(context.Arguments.Get("snapshot"))];
        if (context.Arguments.Get("released") is { } released)
            command.AddRange(["--released", ResolvePath(released)]);
        return RunContract(command, context);
    }

    internal async Task<int> RouteList(ConsoleContext context)
    {
        var arguments = context.Arguments;
        await RouteListRenderer.WriteAsync(
            definition,
            arguments.Get("method"),
            arguments.Get("path"),
            arguments.Has("json"),
            context.Output.Writer,
            context.CancellationToken).ConfigureAwait(false);
        return CommandExitCodes.Success;
    }

    private string Snapshot(string? file) => ResolvePath(file ?? ContractConsole.SnapshotPath);

    private string ResolvePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new CommandFailedException("Path must not be empty.");
        return Path.GetFullPath(path, root);
    }

    private Task<int> RunContract(IReadOnlyList<string> command, ConsoleContext context) =>
        ContractCommand.RunAsync(definition, command, context.Output.Writer, context.Output.ErrorWriter, context.CancellationToken);
}
