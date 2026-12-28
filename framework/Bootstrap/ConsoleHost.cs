using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Validation;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Executes scoped console workloads against a configured Larasharp host.</summary>
public static class ConsoleHost
{
    public static Task RunAsync(
        ApplicationDefinition definition,
        string root,
        Func<IServiceProvider, CancellationToken, Task> action,
        CancellationToken cancellationToken = default) =>
        RunAsync(definition, root, action, command: null, cancellationToken);

    internal static Task RunAsync(
        ApplicationDefinition definition,
        string root,
        Func<IServiceProvider, CancellationToken, Task> action,
        CommandSignatureAttribute? command,
        CancellationToken cancellationToken) =>
        RunAsync(definition, root, async (services, token) =>
        {
            await action(services, token).ConfigureAwait(false);
            return CommandExitCodes.Success;
        }, command, cancellationToken);

    public static Task<int> RunAsync(
        ApplicationDefinition definition,
        string root,
        Func<IServiceProvider, CancellationToken, Task<int>> action,
        CancellationToken cancellationToken = default) =>
        RunAsync(definition, root, action, command: null, cancellationToken);

    internal static async Task<int> RunAsync(
        ApplicationDefinition definition,
        string root,
        Func<IServiceProvider, CancellationToken, Task<int>> action,
        CommandSignatureAttribute? command,
        CancellationToken cancellationToken,
        bool reservesStandardOutput = false,
        TextWriter? errorOutput = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(action);
        using var host = Build(definition, root, definition.LoadConfiguration(root), command, reservesStandardOutput);
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            lifetime.ApplicationStopping,
            cancellationToken);
        var token = linked.Token;
        if (token.IsCancellationRequested)
            return CancellationExit(cancellationToken);
        BackgroundReports? background = null;
        var result = CommandExitCodes.Success;
        try
        {
            try
            {
                if (command?.Boots != false)
                {
                    await host.StartAsync(token).ConfigureAwait(false);
                    background = new BackgroundReports(host.Services, command is null ? null : errorOutput ?? System.Console.Error);
                }
                result = await InvokeAsync(host.Services, action, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                result = CancellationExit(cancellationToken);
            }
            catch (Exception error) when (command is not null && error is not OutOfMemoryException)
            {
                result = await CommandFailure.ReportAsync(error, host.Services, errorOutput).ConfigureAwait(false);
            }
        }
        finally
        {
            if (background is not null)
                result = await StopAsync(host, command, errorOutput, result, background).ConfigureAwait(false);
        }
        return result;
    }

    private static int CancellationExit(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested ? CommandExitCodes.Interrupted : CommandExitCodes.Success;

    private static async Task<int> StopAsync(IHost host, CommandSignatureAttribute? command, TextWriter? errorOutput, int result, BackgroundReports background)
    {
        try
        {
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
            await background.FinishAsync().ConfigureAwait(false);
            return result;
        }
        catch (Exception error) when (command is not null && error is not OutOfMemoryException)
        {
            return await CommandFailure.ReportAsync(error, host.Services, errorOutput).ConfigureAwait(false);
        }
    }

    private static async Task<int> InvokeAsync(IServiceProvider services, Func<IServiceProvider, CancellationToken, Task<int>> action, CancellationToken token)
    {
        var scope = services.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var exitCode = CommandExitCodes.Success;
        await scope.ServiceProvider.GetRequiredService<Func<IServiceProvider, Func<Task>, Task>>()(scope.ServiceProvider, async () =>
            exitCode = await action(scope.ServiceProvider, token).ConfigureAwait(false)).ConfigureAwait(false);
        return exitCode;
    }

    internal static IHost Build(
        ApplicationDefinition definition,
        string root,
        SettingsStore options,
        CommandSignatureAttribute? command,
        bool reservesStandardOutput = false)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = options.Get<AppOptions>().Environment,
            ContentRootPath = root,
        });
        builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
        if (command is not null)
        {
            // The command writes the safe failure to stderr. Keep exception details out of the console provider's stdout.
            // Protocol commands already send their diagnostic log to stderr.
            if (!reservesStandardOutput)
                builder.Logging.AddFilter<ConsoleLoggerProvider>(typeof(ExceptionHandler).FullName, LogLevel.None);
            builder.Logging.AddFilter<ConsoleLoggerProvider>(typeof(QueueManager).FullName, LogLevel.None);
            builder.Logging.AddFilter<ConsoleLoggerProvider>("Microsoft.Extensions.Hosting.Internal.Host", LogLevel.None);
            builder.Services.AddSingleton(new RunningCommand(command.Name));
        }
        FrameworkProviders.Register(builder.Services, options, definition,
            [new ValidationServiceProvider(definition.ApplicationAssembly), definition.CreateCommands()],
            command?.ChecksServers != false);
        builder.Services.AddSingleton(provider => provider.GetRequiredKeyedService<IExceptionReportSink>(typeof(IExceptionReportSink)));
        if (definition.ConfigureExceptions is not null)
            builder.Services.AddSingleton(definition.ConfigureExceptions);
        // A listener may use what a provider prepares while the application starts.
        if (command?.Boots == false)
            builder.Services.RemoveAll<ICommandObserver>();
        return builder.Build();
    }
}
