using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Microsoft.AspNetCore.Hosting;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Starts applications with the built-in WebSocket server, where the channel <c>orders</c> exists in every tenant.</summary>
internal static class TenantBroadcastServer
{
    internal const string AppKey = "tenant-app-key";

    internal static readonly string Environment = $"""
        BROADCAST_CONNECTION=websocket
        BROADCAST_WEBSOCKET_KEY={AppKey}
        BROADCAST_WEBSOCKET_SECRET={new string('s', 40)}
        BROADCAST_ENCRYPTION_MASTER_KEY={Convert.ToBase64String(new byte[32])}
        """;

    internal static Task<TenancyWebApp> StartAsync(TenancyWorkspace workspace, params IServiceProviderModule[] modules) =>
        TenancyWebApp.StartAsync(
            workspace,
            services =>
            {
                var handshakes = new Handshakes();
                services.AddSingleton(handshakes);
                services.AddSingleton<IStartupFilter>(handshakes);
                services.AddSingleton(workspace);
                services.AddTransient(provider => new TenantMembersChannel(provider.GetRequiredService<ITenancy>()));
                services.AddTransient(provider => new TenantBroadcastController(
                    provider.GetRequiredService<IBroadcaster>(), workspace, provider.GetRequiredService<Handshakes>()));
            },
            routes: web =>
            {
                web.MapBroadcastingAuth();
                web.MapBroadcastingWebSockets();
            },
            channels: channels => channels.Channel<TenantMembersChannel>("orders"),
            controllers: [typeof(TenantBroadcastController)],
            modules: modules);
}
