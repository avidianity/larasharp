using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class RuntimeProviderTests
{
    [Fact]
    public async Task CustomDefaultsAndApplicationOverridesWorkTogether()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var config = (await File.ReadAllTextAsync(fixture.PathName, token))
            .Replace("CACHE_STORE=array", "CACHE_STORE=custom", StringComparison.Ordinal)
            .Replace("MAIL_MAILER=log", "MAIL_MAILER=custom", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, config + "\nNOTIFICATION_TRANSPORT=array\n", token);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = fixture.Root });
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        }));
        var services = builder.Services;
        FrameworkProviders.Register(services, ApplicationOptions.Load(fixture.PathName), Application.Configure(), []);
        services.AddCacheDriver<ArrayCache>("custom");
        services.AddKeyedSingleton<IMailTransport, MailFake>("custom");
        using var host = builder.Build();
        await host.StartAsync(token);
        using var scope = host.Services.CreateScope();
        var provider = scope.ServiceProvider;
        await FrameworkProviders.BindAsync(provider, () =>
        {
            var current = ServiceScope.Services;
            Assert.Same(current.Clock, provider.GetRequiredService<TimeProvider>());
            Assert.Same(current.Cache, provider.GetRequiredService<CacheStore>());
            Assert.IsType<MailFake>(current.Mail);
            Assert.IsType<ArrayTransport>(provider.GetRequiredService<INotificationTransport>());
            return Task.CompletedTask;
        });
        Assert.Throws<InvalidOperationException>(() => ServiceScope.Services);
        await host.StopAsync(token);
    }
}
