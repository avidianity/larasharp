using Larasharp.Framework.Console;

namespace Larasharp.App.Bootstrap;

internal static class ConsoleHost
{
    internal static Task RunAsync(string root, Func<IServiceProvider, CancellationToken, Task> action) =>
        RunAsync(root, async (services, token) =>
        {
            await action(services, token).ConfigureAwait(false);
            return CommandExitCodes.Success;
        });

    internal static async Task<int> RunAsync(string root, Func<IServiceProvider, CancellationToken, Task<int>> action)
    {
        var options = EnvironmentFile.Load(root);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = options.App.Environment,
            ContentRootPath = root,
        });
        builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
        Providers.Register(builder.Services, options, [new ConsoleServiceProvider(typeof(ConsoleHost).Assembly)]);
        using var host = builder.Build();
        var token = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        await host.StartAsync(token).ConfigureAwait(false);
        try
        {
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
            return CommandExitCodes.Success;
        }
        finally
        {
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
