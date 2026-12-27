using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Bootstrap.Http;

/// <summary>Keeps request limits and idempotency claims next to the entries of the cache. They stay when the caller rolls back.</summary>
/// <param name="files">The SQL files of the installed packages.</param>
/// <param name="prefix">Separates the entries of this application from others in the same table.</param>
internal sealed class HttpPostgres(PackageSqlFiles files, string prefix) : IInitializable
{
    private const string Package = "Larasharp.Framework";

    public static IReadOnlyList<PackageSql> Files { get; } =
        PackageSql.FindAll(Package, typeof(HttpPostgres).Assembly, "Larasharp.Framework.Bootstrap.Sql");

    public EmbeddedSql Sql { get; } = files.Separate(Package, "cache");
    public string LimitScope { get; } = prefix + "limit";
    public string ClaimScope { get; } = prefix + "claim";

    public static HttpPostgres Create(ApplicationOptions config, PackageSqlFiles files) =>
        new(files, $"http:{config.App.Environment}:{HttpRedis.Hash(config.App.Name)}:");

    public Task EnsureSchemaAsync(CancellationToken cancellationToken) =>
        DriverLifecycle.InitializeAsync(this, cancellationToken);

    Task IInitializable.InitializeAsync(CancellationToken cancellationToken) => Sql.ExecuteAsync("http_schema", cancellationToken);
}
