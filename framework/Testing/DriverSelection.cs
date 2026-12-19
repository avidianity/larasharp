using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Drivers;
using Azure.Storage.Blobs;
using Npgsql;
using StackExchange.Redis;

namespace Larasharp.Framework.Testing;

internal sealed class DriverSelection(string defaultStore, string defaultDisk)
{
    private readonly ArrayCache memory = new();

    public NpgsqlDataSource? Database { get; init; }
    public IDatabase? Redis { get; init; }
    public BlobContainerClient? Container { get; init; }
    public string? LocalDirectory { get; init; }

    public ICacheDriver Store(string? name = null) => (name ?? defaultStore) switch
    {
        "array" => memory,
        "null" => new NullCache(),
        "database" when Database != null => new PostgresCache(Database),
        "redis" when Redis != null => new RedisCache(Redis),
        _ => throw new InvalidOperationException("Unknown or unconfigured cache store."),
    };

    public IFilesystemDriver Disk(string? name = null) => (name ?? defaultDisk) switch
    {
        "local" when LocalDirectory != null => new LocalStorage(LocalDirectory),
        "azure" when Container != null => new AzureStorage(Container),
        _ => throw new InvalidOperationException("Unknown or unconfigured storage disk."),
    };
}
