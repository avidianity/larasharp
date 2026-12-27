using Larasharp.Framework.Configuration;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Larasharp.Tests.Unit.Notifications;

public sealed class NotificationSettingsTests
{
    [Fact]
    public void DefaultsToLogAndAllowsSettingsStoreOverride()
    {
        var store = new SettingsStore(new Dictionary<string, string>());
        Assert.Equal("log", store.Get<NotificationSettings>().Transport);

        store.Change<NotificationSettings>((settings, _) => settings with { Transport = "array" });
        Assert.Equal("array", store.Get<NotificationSettings>().Transport);
    }

    [Fact]
    public void RejectsMissingAndUnknownTransportsWithoutLeakingSecrets()
    {
        var services = BuildServices(new Dictionary<string, string>());
        Assert.Equal("NOTIFICATION_TRANSPORT is required.",
            Assert.Throws<InvalidDataException>(() => new NotificationSettings("").Check(services)).Message);

        var unknown = BuildServices(new Dictionary<string, string> { ["NOTIFICATION_TRANSPORT"] = "pager" });
        Assert.Equal("NOTIFICATION_TRANSPORT names a driver that no installed package registers. Registered: array, log.",
            Assert.Throws<InvalidDataException>(() => unknown.GetRequiredService<NotificationSettings>().Check(unknown)).Message);

        var secretUrl = BuildServices(new Dictionary<string, string> { ["NOTIFICATION_TRANSPORT"] = "https://user:topsecret@example.test" });
        var error = Assert.Throws<InvalidDataException>(() => secretUrl.GetRequiredService<NotificationSettings>().Check(secretUrl));
        Assert.Equal("NOTIFICATION_TRANSPORT names a driver that no installed package registers. Registered: array, log.", error.Message);
        Assert.DoesNotContain("topsecret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AllowsCustomTransportRegistrationWithAnyName()
    {
        var store = new SettingsStore(new Dictionary<string, string> { ["NOTIFICATION_TRANSPORT"] = "custom" });
        var services = new ServiceCollection();
        services.AddSingleton(store);
        services.AddSingleton<INotificationTransport>(new ArrayTransport());
        new NotificationServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<NotificationSettings>().Check(provider);
        Assert.IsType<ArrayTransport>(provider.GetRequiredService<INotificationTransport>());
    }

    private static ServiceProvider BuildServices(IReadOnlyDictionary<string, string> variables)
    {
        var store = new SettingsStore(variables);
        var services = new ServiceCollection();
        services.AddSingleton(store);
        services.AddSingleton<ILogger<Notifier>>(NullLogger<Notifier>.Instance);
        new MailServiceProvider().Register(services);
        new NotificationServiceProvider().Register(services);
        return services.BuildServiceProvider();
    }
}
