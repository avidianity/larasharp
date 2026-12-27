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
            ("cache.store", options.Cache.Store),
            ("queue.connection", options.Queue.Connection),
            ("cache.default", options.Cache.Store),
            ("queue.default", options.Queue.Connection),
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
