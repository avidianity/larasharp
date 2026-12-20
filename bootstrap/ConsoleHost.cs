using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.App.Bootstrap;

internal static class ConsoleHost
{
    internal static async Task RunAsync(string root, Func<IServiceProvider, CancellationToken, Task> action)
    {
        var options = EnvironmentFile.Load(root);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = options.App.Environment,
            ContentRootPath = root,
        });
        builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
        Providers.Register(builder.Services, options, [new ConsoleServiceProvider(typeof(ConsoleHost).Assembly)]);
        foreach (var module in Discovery.Create<IModule>(typeof(ConsoleHost).Assembly))
            module.Register(builder.Services);
        using var host = builder.Build();
        var token = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        await host.StartAsync(token).ConfigureAwait(false);
        try
        {
            var scope = host.Services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
                await Providers.BindAsync(scope.ServiceProvider, () => action(scope.ServiceProvider, token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
