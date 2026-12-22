using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation;

namespace Larasharp.App.Bootstrap;

internal static class ConsoleHost
{
    internal static Task RunAsync(
        string root,
        Func<IServiceProvider, CancellationToken, Task> action,
        CancellationToken cancellationToken = default) =>
        RunAsync(root, async (services, token) =>
        {
            await action(services, token).ConfigureAwait(false);
            return CommandExitCodes.Success;
        }, cancellationToken);

    internal static async Task<int> RunAsync(
        string root,
        Func<IServiceProvider, CancellationToken, Task<int>> action,
        CancellationToken cancellationToken = default)
    {
        var options = EnvironmentFile.Load(root);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = options.App.Environment,
            ContentRootPath = root,
        });
        builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
        Providers.Register(builder.Services, options, [new ConsoleServiceProvider(typeof(ConsoleHost).Assembly)]);
        builder.Services.AddSingleton<Action<ExceptionConfiguration>>(Exceptions.Configure);
        using var host = builder.Build();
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
            await host.StartAsync(token).ConfigureAwait(false);
            started = true;
            var scope = host.Services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var exitCode = CommandExitCodes.Success;
                await Providers.BindAsync(scope.ServiceProvider, async () =>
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
        finally
        {
            if (started)
                await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
