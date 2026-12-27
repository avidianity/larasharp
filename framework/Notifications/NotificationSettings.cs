using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Notifications.Contracts;

namespace Larasharp.Framework.Notifications;

/// <summary>The settings of notification delivery.</summary>
public sealed record NotificationSettings(string Transport = "log") : ISettings<NotificationSettings>
{
    /// <inheritdoc />
    public static string Section => "notifications";

    /// <inheritdoc />
    public static NotificationSettings Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.String("NOTIFICATION_TRANSPORT", "log"));
    }

    /// <summary>Checks that the selected notification transport is registered.</summary>
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(Transport))
            throw SettingsError.Missing("NOTIFICATION_TRANSPORT");

        // The factory of this package checks the transport name. A transport of the application needs no name.
        _ = services.GetService<INotificationTransport>();
    }
}
