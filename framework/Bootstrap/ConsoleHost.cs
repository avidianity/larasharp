using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Logging;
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
        bool reservesStandardOutput = false)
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
            return cancellationToken.IsCancellationRequested
                ? CommandExitCodes.Interrupted
                : CommandExitCodes.Success;
        var started = false;
        try
        {
            if (command?.Boots != false)
            {
                await host.StartAsync(token).ConfigureAwait(false);
                started = true;
            }

            var scope = host.Services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var exitCode = CommandExitCodes.Success;
                await scope.ServiceProvider.GetRequiredService<Func<IServiceProvider, Func<Task>, Task>>()(scope.ServiceProvider, async () =>
                    exitCode = await action(scope.ServiceProvider, token).ConfigureAwait(false)).ConfigureAwait(false);
                return exitCode;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return cancellationToken.IsCancellationRequested
                ? CommandExitCodes.Interrupted
                : CommandExitCodes.Success;
        }
        catch (Exception error) when (command is not null && error is not OutOfMemoryException)
        {
            await LogFailureAsync(host.Services, error).ConfigureAwait(false);
            if (Describe(host.Services, error) is { } message)
                throw new CommandFailedException(message, error);
            throw;
        }
        finally
        {
            if (started)
                await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task LogFailureAsync(IServiceProvider services, Exception error)
    {
        try
        {
            var options = services.GetRequiredService<LogOptions>();
            if (Severity.Error > options.LevelFor(options.Channel))
                return;
            IEnumerable<string> channels = options.Channel == "stack" ? options.Stack : [options.Channel];
            var files = channels.Where(static channel => channel is "daily" or "single").ToArray();
            if (files.Length == 0)
                return;
            var scope = services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var log = scope.ServiceProvider.GetRequiredService<Log>().Stack(files);
                await log.WriteAsync(Severity.Error, "console.failed", error,
                    [new("exception", error.ToString())], CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceError("Could not log the command failure: {0}", failure);
        }
    }

    private static string? Describe(IServiceProvider services, Exception error)
    {
        if (error is OperationCanceledException or OutOfMemoryException or CommandFailedException)
            return null;
        foreach (var describer in services.GetServices<IFailureDescriber>())
            if (describer.Describe(error) is { } message)
                return message;
        return null;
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
            builder.Logging.AddFilter<ConsoleLoggerProvider>("Microsoft.Extensions.Hosting.Internal.Host", LogLevel.None);
            builder.Services.AddSingleton(new RunningCommand(command.Name));
        }
        FrameworkProviders.Register(builder.Services, options, definition,
            [new ValidationServiceProvider(definition.ApplicationAssembly), definition.CreateCommands()],
            command?.ChecksServers != false);
        if (definition.ConfigureExceptions is not null)
            builder.Services.AddSingleton(definition.ConfigureExceptions);
        // A listener may use what a provider prepares while the application starts.
        if (command?.Boots == false)
            builder.Services.RemoveAll<ICommandObserver>();
        return builder.Build();
    }
}
