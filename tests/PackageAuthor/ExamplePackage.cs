using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Drivers;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Testing;

namespace Larasharp.Tests.PackageAuthor;

public static class ExamplePackage
{
    public static async Task<(int Migrations, int Tenants, string? Cached, string? Event)> RunAsync(string root, CancellationToken token)
    {
        var driver = new ExampleDatabase();
        var options = driver.ReadSettings(new SettingsStore(new Dictionary<string, string>()).CreateEnv(), "main", root);
        var manager = new DatabaseManager(new Dictionary<string, IDatabaseDriver> { [driver.Name] = driver }, options);
        await using var managerLifetime = manager.ConfigureAwait(false);
        var files = new PackageSqlFiles(manager, Files());
        await using var filesLifetime = files.ConfigureAwait(false);
        files.Check();
        var migrations = await files.PublishAsync(root, token).ConfigureAwait(false);
        var runner = new MigrationRunner(manager.CentralConnection(), Path.Combine(root, "database"));
        await runner.MigrateAsync(cancellationToken: token).ConfigureAwait(false);
        var tenants = await files.Central(TenancyServiceProvider.Package)
            .ListAsync("list_tenants", static row => row.GetString(1), token).ConfigureAwait(false);

        var cacheDriver = new ExampleCache(new DatabaseCache(files));
        var queueDriver = new ExampleQueue(new DatabaseQueueDriver(files, manager));
        await DriverContracts.VerifyDatabaseDriverAsync(manager.CentralConnection, token).ConfigureAwait(false);
        await DriverContracts.VerifyCacheDriverAsync(() => cacheDriver, cancellationToken: token).ConfigureAwait(false);
        await DriverContracts.VerifyAtomicStoreAsync(time => new DatabaseAtomicStore(files, manager, time), cancellationToken: token).ConfigureAwait(false);
        await DriverContracts.VerifyNotificationStoreAsync(() => new DatabaseNotificationStore(files, manager), token).ConfigureAwait(false);
        await DriverContracts.VerifyQueueDriverAsync(
            () => queueDriver,
            () => new DatabaseFailedJobStore(files, manager),
            () => new DatabaseBatchStore(files, manager, TimeProvider.System),
            cancellationToken: token).ConfigureAwait(false);

        var cache = new CacheStore(cacheDriver, "sample", TimeProvider.System.GetUtcNow);
        var broadcast = new ExampleBroadcast();
        var services = new ServiceCollection().AddSingleton(cache).AddSingleton<IBroadcastDriver>(broadcast)
            .AddSingleton<INotificationChannel>(new ExampleChannel()).BuildServiceProvider();
        await using var serviceLifetime = services.ConfigureAwait(false);
        var queue = new QueueManager(new QueueSetup
        {
            Default = "sample",
            Connections = [new QueueConnection("sample", queueDriver)],
            Registry = new JobRegistry().Add(typeof(ReceiptJob)),
            Atomics = new MemoryAtomicStore(TimeProvider.System),
            Services = services,
        });
        await queue.Jobs.DispatchAsync(new ReceiptJob(), new DispatchOptions(), token).ConfigureAwait(false);
        var worker = new Worker(queue, new WorkerOptions());
        if (await worker.RunNextAsync(token).ConfigureAwait(false) != JobOutcome.Succeeded)
            throw new InvalidOperationException("The receipt job did not complete.");
        return (migrations.Count, tenants.Count, await cache.GetAsync("receipt", token).ConfigureAwait(false), broadcast.LastEvent);
    }

    private static IEnumerable<PackageSql> Files()
    {
        var assembly = typeof(ExamplePackage).Assembly;
        return PackageSql.FindAll(DatabaseCacheServiceProvider.Package, assembly, "Example.Cache.Sql")
            .Concat(PackageSql.FindAll(DatabaseNotificationServiceProvider.Package, assembly, "Example.Notifications.Sql"))
            .Concat(PackageSql.FindAll(DatabaseQueueServiceProvider.Package, assembly, "Example.Queue.Sql"))
            .Concat(PackageSql.FindAll(TenancyServiceProvider.Package, assembly, "Example.Tenancy.Sql"));
    }

    private sealed class ReceiptJob : Job
    {
        public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            var services = context.Jobs.Services!;
            var delivery = services.GetRequiredService<INotificationChannel>()
                .Render(new Receipt(), new Recipient("reader"), new NotificationFormat(TimeZoneInfo.Utc));
            await services.GetRequiredService<CacheStore>().PutAsync(delivery.Subject, delivery.Body, TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
            var message = BroadcastMessage.Prepare([delivery.Channel], delivery.Subject, new Dictionary<string, object?>());
            await services.GetRequiredService<IBroadcastDriver>().BroadcastAsync(message, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class ExampleCache(ICacheDriver storage) : ICacheDriver
    {
        public StoreReach Reach => storage.Reach;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) =>
            storage.ExecuteAsync(operation with { Scope = operation.Scope + ":sample" }, cancellationToken);
    }

    private sealed class ExampleBroadcast : IBroadcastDriver
    {
        public string Name => "sample";
        public string? LastEvent { get; private set; }

        public Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default)
        {
            LastEvent = message.EventName;
            return Task.CompletedTask;
        }

        public Task<BroadcastAuthResult> AuthorizeAsync(string channelName, string socketId, object? channelData = null,
            CancellationToken cancellationToken = default) => Task.FromResult(BroadcastAuthResult.Denied());
    }

    private sealed class Receipt : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => ["sample"];
    }

    private sealed class ExampleChannel : INotificationChannel
    {
        public Delivery Render(Notification notification, Recipient recipient, NotificationFormat format) =>
            new(notification.GetType().Name, notification.Via(recipient)[0], recipient, recipient.Id, "receipt", "sent");
    }
}
