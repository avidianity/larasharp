using Larasharp.Framework.Encryption;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Bootstrap;

/// <summary>
/// Refuses single-server drivers and stores at startup when <c>APP_MULTI_SERVER=true</c>.
/// </summary>
internal static class MultiServerValidator
{
    public static void Validate(IServiceProvider services, SettingsStore options)
    {
        if (!options.Get<AppOptions>().MultiServer)
            return;

        List<Issue> issues = [];
        CheckStorage(services, options, issues);
        CheckCacheAndDatabase(services, issues);
        CheckHttp(services, issues);
        CheckQueue(services, issues);
        CheckMessaging(services, issues);
        CheckAuth(services, issues);

        if (issues.Count == 0)
            return;

        var error = new InvalidDataException(FormatMessage(issues));
        error.Data["larasharp.config.safe"] = true;
        throw error;
    }

    private static void CheckStorage(IServiceProvider services, SettingsStore options, List<Issue> issues)
    {
        if (options.Get<EncryptionOptions>().Key is null)
        {
            issues.Add(new(
                "APP_KEY",
                "APP_KEY is not configured, so each server generates a different random encryption key.",
                "Run 'key:generate' or set APP_KEY to the same base64 key across all servers."));
        }
        var storage = services.GetRequiredService<StorageOptions>();
        CheckInstance(issues, "FILESYSTEM_DISK", services.GetKeyedService<IFilesystemDriver>(storage.Disk));
        if (storage.FileKeyGenerated)
        {
            issues.Add(new(
                "FILESYSTEM_KEY",
                "FILESYSTEM_KEY was generated randomly for this process, so each server signs temporary file URLs with a different key.",
                "Set FILESYSTEM_KEY to a shared 64-character hexadecimal key across all servers."));
        }
        CheckInstance(issues, "MAINTENANCE_DRIVER", services.GetService<IMaintenanceMode>());
    }

    private static void CheckCacheAndDatabase(IServiceProvider services, List<Issue> issues)
    {
        CheckInstance(issues, "CACHE_STORE", services.GetKeyedService<ICacheDriver>(services.RequireSettings<CacheOptions>().Store));
        var database = services.GetService<DatabaseOptions>();
        if (database is not null && database.IsConfigured(services) && database.ResolveDriverName(services) is { } driver)
            CheckInstance(issues, "DB_CONNECTION", services.GetKeyedService<IDatabaseDriver>(driver));
    }

    private static void CheckHttp(IServiceProvider services, List<Issue> issues)
    {
        CheckInstance(issues, "RATE_LIMIT_PER_MINUTE", services.GetService<IThrottleStore>() ?? services.GetService<RequestLimiter>()?.Store);
        CheckInstance(issues, "HTTP_IDEMPOTENCY", services.GetService<IIdempotencyClaimStore>() ?? services.GetService<IdempotencyStore>()?.Store);
    }

    private static void CheckQueue(IServiceProvider services, List<Issue> issues)
    {
        var setup = services.GetService<QueueSetup>();
        if (setup is null)
            return;
        var selected = setup.Connections.FirstOrDefault(connection =>
            string.Equals(connection.Name, setup.Default, StringComparison.Ordinal));
        CheckInstance(issues, "QUEUE_CONNECTION", selected?.Driver);

        // The sync queue reaches only this process, but keeps no job that another server could miss.
        if (selected?.Driver.Reach == StoreReach.Machine)
        {
            issues.Add(new(
                "QUEUE_CONNECTION",
                $"The queue connection '{selected.Name}' keeps its jobs on one machine.",
                "Set QUEUE_CONNECTION to a connection that every server reaches."));
        }
        CheckAtomics(issues, setup.Atomics);
        CheckInstance(issues, "IFailedJobStore", setup.Failed);
        CheckInstance(issues, "IBatchStore", setup.Batches);
    }

    private static void CheckAtomics(List<Issue> issues, IAtomicStore store)
    {
        if (store.Reach == StoreReach.Everywhere)
            return;
        var place = store.Reach == StoreReach.Process ? "in process memory" : "on one machine";
        issues.Add(new(
            "IAtomicStore",
            $"{store.GetType().Name} keeps job locks, scheduler locks, rate limits, and restart signals {place}.",
            "Configure REDIS_CONNECTION, configure PostgreSQL (DB_CONNECTION=pgsql), or register a shared IAtomicStore."));
    }

    private static void CheckMessaging(IServiceProvider services, List<Issue> issues)
    {
        var mail = services.GetRequiredService<MailSettings>();
        CheckInstance(issues, "BROADCAST_CONNECTION", services.GetService<IBroadcastDriver>());
        CheckInstance(issues, "MAIL_MAILER", services.GetService<IMailTransport>());
        CheckMailPool(services, "MAIL_FAILOVER_MAILERS", mail.Mailer == "failover" ? mail.FailoverMailers : [], issues);
        CheckMailPool(services, "MAIL_ROUNDROBIN_MAILERS", mail.Mailer == "roundrobin" ? mail.RoundRobinMailers : [], issues);
        CheckInstance(issues, "NOTIFICATION_TRANSPORT", services.GetService<INotificationTransport>());
        CheckInstance(issues, "INotificationStore", services.GetService<INotificationStore>());
    }

    private static void CheckMailPool(
        IServiceProvider services,
        string setting,
        IReadOnlyList<string> names,
        List<Issue> issues)
    {
        foreach (var name in names)
            CheckInstance(issues, setting, services.GetKeyedService<IMailTransport>(name));
    }

    private static void CheckAuth(IServiceProvider services, List<Issue> issues)
    {
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        if (provider.GetService<IAuthManager>() is { } auth)
            CheckInstance(issues, "AUTH_GUARD", auth.Guard());
        CheckInstance(issues, "IAuthUserProvider", provider.GetService<IAuthUserProvider>());
    }

    private static void CheckInstance(List<Issue> issues, string setting, object? instance)
    {
        if (instance is ISingleServerOnly { IsSingleServerOnly: true } single)
            issues.Add(new(setting, single.SingleServerReason, single.SingleServerFix));
    }

    private static string FormatMessage(List<Issue> issues)
    {
        var noun = issues.Count == 1 ? "issue" : "issues";
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"APP_MULTI_SERVER=true refused {issues.Count} single-server configuration {noun}:");
        foreach (var issue in issues)
        {
            builder.AppendLine();
            builder.Append(CultureInfo.InvariantCulture, $"- {issue.Setting}: {issue.Reason} Fix: {issue.Fix}");
        }
        return builder.ToString();
    }

    private sealed record Issue(string Setting, string Reason, string Fix);
}
