using Larasharp.Framework.Notifications.Contracts;

namespace Larasharp.Framework.Notifications;

/// <summary>Fluent on-demand routing extensions for <see cref="INotifier"/>.</summary>
public static class NotifierExtensions
{
    /// <summary>Begins an on-demand anonymous notification routed to <paramref name="address"/> on <paramref name="channel"/>.</summary>
    public static OnDemandNotification Route(this INotifier notifier, string channel, string address) =>
        new(notifier, channel, address);
}
