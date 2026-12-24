using System.Collections.Concurrent;

namespace Larasharp.Framework.Configuration;

internal static class ConfigRepositorySeeder
{
    internal static void Seed(ConcurrentDictionary<string, object?> entries, ApplicationOptions options)
    {
        SetAll(entries, [
            ("app.name", options.App.Name),
            ("app.env", options.App.Environment),
            ("app.instance", options.App.Instance),
            ("app.debug", options.App.Debug),
            ("app.multi_server", options.App.MultiServer),
            ("app.maintenance.driver", options.App.MaintenanceDriver),
            ("app.timezone", options.App.Timezone),
            ("app.locale", options.App.Locale),
            ("app.fallback_locale", options.App.FallbackLocale),
            ("app.url", options.App.Url?.AbsoluteUri),
            ("app.cipher", options.Encryption.Cipher),
            ("app.key", options.Encryption.Key),
            ("cookies.path", options.Cookies.Path),
            ("cookies.domain", options.Cookies.Domain),
            ("cookies.secure", options.Cookies.Secure),
            ("cookies.http_only", options.Cookies.HttpOnly),
            ("cookies.same_site", options.Cookies.SameSite),
            ("database.driver", options.Database.Driver),
            ("database.host", options.Database.Host),
            ("database.port", options.Database.Port),
            ("database.name", options.Database.Database),
            ("cache.store", options.Cache.Store),
            ("queue.connection", options.Queue.Connection),
            ("filesystem.disk", options.Storage.Disk),
            ("filesystem.shared", options.Storage.Shared),
            ("broadcasting.default", options.Broadcast.Default),
            ("hashing.driver", options.Hashing.Driver),
            ("hashing.bcrypt.rounds", options.Hashing.Bcrypt.Rounds),
            ("hashing.bcrypt.verify", options.Hashing.Bcrypt.Verify),
            ("hashing.bcrypt.limit", options.Hashing.Bcrypt.Limit),
            ("hashing.argon.memory", options.Hashing.Argon.Memory),
            ("hashing.argon.threads", options.Hashing.Argon.Threads),
            ("hashing.argon.time", options.Hashing.Argon.Time),
            ("hashing.argon.verify", options.Hashing.Argon.Verify),
            ("auth.guard", options.Auth.Default),
            ("mail.mailer", options.Mail.Mailer),
            ("logging.channel", options.Log.Channel),
            ("logging.level", options.Log.DefaultLevel),
            ("rate_limits.per_minute", options.RateLimits.PerMinute),
            ("telemetry.enabled", options.Telemetry.Enabled),
            ("database.default", options.Database.Driver),
            ("database.connections.pgsql.driver", options.Database.Driver),
            ("database.connections.pgsql.host", options.Database.Host),
            ("database.connections.pgsql.port", options.Database.Port),
            ("database.connections.pgsql.database", options.Database.Database),
            ("database.connections.pgsql.username", options.Database.Username),
            ("database.connections.pgsql.sticky", options.Database.Sticky),
            ("database.connections.pgsql.require_history_triggers", options.Database.RequireHistoryTriggers),
            ("cache.default", options.Cache.Store),
            ("queue.default", options.Queue.Connection),
            ("filesystems.default", options.Storage.Disk),
            ("filesystems.shared", options.Storage.Shared),
            ("filesystems.disks.local.url", options.FileOrigin.AbsoluteUri),
            ("filesystems.disks.azure.container", options.AzureContainer),
            ("mail.default", options.Mail.Mailer),
            ("mail.from.address", options.Mail.From),
            ("mail.from.name", options.Mail.FromName),
            ("mail.mailers.smtp.host", options.Mail.Smtp?.Host),
            ("mail.mailers.smtp.port", options.Mail.Smtp?.Port),
            ("mail.mailers.smtp.starttls", options.Mail.Smtp?.StartTls),
            ("logging.default", options.Log.Channel),
            ("logging.channels.stack.channels", options.Log.Stack),
            ("logging.channels.daily.days", options.Log.DailyDays),
            ("auth.defaults.guard", options.Auth.Default),
            ("broadcasting.connections.websocket.path", options.Broadcast.WebSocket.Path),
        ]);

        foreach (var (key, value) in options.Services)
        {
            if (value is not null)
                entries["services." + key] = value;
        }

        foreach (var (key, value) in options.Custom)
        {
            if (value is not null)
                entries[key] = value;
        }
    }

    private static void SetAll(ConcurrentDictionary<string, object?> entries, ReadOnlySpan<(string Key, object? Value)> items)
    {
        foreach (var (key, value) in items)
        {
            if (value is not null)
                entries[key] = value;
        }
    }
}
