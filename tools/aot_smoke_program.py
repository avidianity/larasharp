"""The C# program that verify_aot.py publishes and runs."""


def render_program():
    return """using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Context;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Targets;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Cookies;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Testing;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Framework.Pagination;
using Larasharp.Framework.Process;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Validation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

static void Assert(bool ok, string msg) { if (!ok) throw new InvalidOperationException(msg); }

var clock = new Clock(); clock.Freeze(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
var tU = clock.NewUlidId<AotTag>(); var tE = clock.NewId<AotTag>(); var tL = new IntId<AotTag>(7);
Assert(JsonSerializer.Deserialize(JsonSerializer.Serialize(tU, AotJson.Default.UlidIdAotTag), AotJson.Default.UlidIdAotTag) == tU && JsonSerializer.Serialize(new UlidId<AotTag>(Ulid.MaxValue), AotJson.Default.UlidIdAotTag) == '"' + Ulid.MaxValue.ToString() + '"', "AOT UlidId failed");
Assert(JsonSerializer.Deserialize(JsonSerializer.Serialize(tE, AotJson.Default.EntityIdAotTag), AotJson.Default.EntityIdAotTag) == tE && JsonSerializer.Deserialize(JsonSerializer.Serialize(tL, AotJson.Default.IntIdAotTag), AotJson.Default.IntIdAotTag) == tL, "AOT TypedId failed");
var d = JsonSerializer.Deserialize("{\\\"U1\\\":\\\"01aryz6s41tsv4rrffq69g5fav\\\",\\\"U2\\\":\\\"7zzzzzzzzzzzzzzzzzzzzzzzzz\\\",\\\"E1\\\":\\\"0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10\\\",\\\"E2\\\":\\\"0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b11\\\",\\\"L1\\\":11,\\\"L2\\\":22,\\\"UMap\\\":{\\\"01aryz6s41tsv4rrffq69g5fav\\\":\\\"a\\\"},\\\"EMap\\\":{\\\"0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10\\\":\\\"b\\\"},\\\"LMap\\\":{\\\"33\\\":\\\"c\\\"}}", AotJson.Default.DeserDto)!;
Assert(d.U1.ToString() == "01aryz6s41tsv4rrffq69g5fav" && d.U2.ToString() == "7zzzzzzzzzzzzzzzzzzzzzzzzz" && d.E1.Value.Version == 7 && d.E2.Value.Version == 7 && d.L1.Value == 11 && d.L2.Value == 22 && d.UMap.Count == 1 && d.EMap.Count == 1 && d.LMap.Count == 1, "AOT deserialize-only TypedId failed");
Assert(Str.Limit("hello world", 5) == "hello..." && Str.Mask("secret@example.com", '*', 2, 4) == "se****@example.com", "Str failed");
Assert(await new Timebox(clock).CallAsync((_, _) => Task.FromResult(42), TimeSpan.Zero) == 42, "Timebox failed");

var encKey = Encrypter.GenerateKey();
var encrypter = new Encrypter(encKey);
Assert(encrypter.DecryptString(encrypter.EncryptString("hello-aot")) == "hello-aot", "Encrypter failed");

var hashServices = new ServiceCollection();
new HashingServiceProvider().Register(hashServices);
new BcryptHashingServiceProvider().Register(hashServices);
new Argon2HashingServiceProvider().Register(hashServices);
using var hashProvider = hashServices.BuildServiceProvider();
var hasher = hashProvider.GetRequiredService<IHashManager>();
var bcryptHash = hasher.Driver("bcrypt").Make("secret-pw");
Assert(hasher.Driver("bcrypt").Check("secret-pw", bcryptHash), "Bcrypt failed");
var argonHash = hasher.Driver("argon2id").Make("secret-pw");
Assert(hasher.Driver("argon2id").Check("secret-pw", argonHash) && hasher.IsHashed(argonHash) && hasher.NeedsRehash(argonHash), "Argon2id failed");

var jwtKey = JwtSigningKey.FromSymmetric(new Secret("0123456789abcdef0123456789abcdef"), "k1");
var jwt = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.HS256, SigningKey = jwtKey, Issuer = "smoke", Audience = "smoke" }, clock);
var token = jwt.CreateToken(new Dictionary<string, object?> { ["sub"] = "u-1" });
Assert(jwt.Validate(token).Subject == "u-1", "JWT validate failed");

var ctx = new ContextRepository();
ctx.Add("trace", "t-1").AddHidden("secret", "h-1");
var restored = new ContextRepository();
restored.Hydrate(ctx.Dehydrate());
Assert(restored.Get<string>("trace") == "t-1" && restored.GetHidden<string>("secret") == "h-1", "Context failed");

var messages = MessageCatalog.Load(AppContext.BaseDirectory);
static void CheckCursor<T>(T value, MessageCatalog messages)
{
    var decoded = PageQuery.Create(10, PageQuery.Encode(value, backward: false)).GetKey<T>(messages);
    Assert(EqualityComparer<T>.Default.Equals(decoded, value), $"Cursor mismatch for {typeof(T).Name}");
}
CheckCursor("alpha", messages);
CheckCursor(42, messages);
CheckCursor<int?>(99, messages);
CheckCursor(9876543210L, messages);
CheckCursor(Guid.Parse("11111111-2222-3333-4444-555555555555"), messages);
CheckCursor(Ulid.Parse("01arz3ndektsv4rrffq69g5fav"), messages);
CheckCursor(new DateTimeOffset(2026, 6, 15, 12, 30, 0, TimeSpan.Zero), messages);

using var arrayCache = new ArrayCache(clock);
var cacheStore = new CacheStore(arrayCache, "smoke", () => clock.Now());
await cacheStore.PutAsync("k", "v", TimeSpan.FromMinutes(5));
Assert(await cacheStore.GetAsync("k") == "v", "Cache failed");

var disk = new StorageDisk(new MemoryStorage(), new Uri("https://files.example.test/"), encKey, () => clock.Now());
using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("payload")))
    await disk.PutAsync("a/b.txt", stream, Visibility.Public);
Assert(await disk.ExistsAsync("a/b.txt"), "Storage failed");

var (exe, argv) = OperatingSystem.IsWindows() ? ("cmd", new[] { "/c", "echo", "ok" }) : ("/bin/echo", new[] { "ok" });
Assert((await new ProcessFactory(new SystemProcessRunner()).RunAsync(exe, argv)) is { Successful: true, Output: var o } && o.Contains("ok", StringComparison.Ordinal), "Process failed");

var pgsqlOptions = PostgresConnectionOptions.FromConnectionString("aot", "Host=127.0.0.1;Port=1;Username=aot;Database=aot;Timeout=1");
await using (var pgsqlDb = new DatabaseConnection("aot", new PostgresDatabaseDriver(), new PostgresDatabaseDriver().CreateDataSource(pgsqlOptions)))
{
    var refusal = "";
    try
    {
        await pgsqlDb.ScalarAsync<Guid>($"SELECT {Guid.Empty}");
    }
    catch (Exception error) when (error is System.Data.Common.DbException)
    {
        refusal = pgsqlDb.Driver.DescribeConnectionFailure(error) ?? "";
    }

    Assert(refusal.Length > 0, "PostgreSQL connection failure is not described");
}

var sqliteDriver = new SqliteDatabaseDriver();
var sqliteOptions = new SqliteConnectionOptions("aot", ":memory:");
await using (var sqliteDb = new DatabaseConnection("aot", sqliteDriver, sqliteDriver.CreateDataSource(sqliteOptions)))
{
    await sqliteDb.ExecuteAsync(SqlQuery.Raw("CREATE TABLE aot_items (id TEXT PRIMARY KEY, ulid_id TEXT NOT NULL, created_at TEXT NOT NULL, kind INTEGER NOT NULL);"));
    var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
    var ulid = Ulid.New();
    var stamp = new DateTimeOffset(2026, 6, 15, 12, 30, 0, TimeSpan.FromHours(8));
    await sqliteDb.ExecuteAsync($"INSERT INTO aot_items (id, ulid_id, created_at, kind) VALUES ({id}, {ulid}, {stamp}, {DayOfWeek.Monday})");
    Assert(await sqliteDb.ScalarAsync<Guid>($"SELECT id FROM aot_items WHERE id = {id}") == id, "SQLite Guid failed");
    Assert(await sqliteDb.ScalarAsync<Ulid>($"SELECT ulid_id FROM aot_items WHERE ulid_id = {ulid}") == ulid, "SQLite Ulid failed");
    Assert(await sqliteDb.ScalarAsync<DateTimeOffset>($"SELECT created_at FROM aot_items WHERE id = {id}") == stamp, "SQLite DateTimeOffset failed");
    Assert(await sqliteDb.ScalarAsync<DayOfWeek>($"SELECT kind FROM aot_items WHERE id = {id}") == DayOfWeek.Monday, "SQLite Enum failed");

    var oauthProvider = new OAuthServiceProvider(oauth =>
    {
        oauth.Issuer = "https://auth.example.test";
        oauth.ConsentUrl = new Uri("https://auth.example.test/consent");
        oauth.Scope("orders:read", "Read your orders");
    });
    using var schema = new StreamReader(typeof(OAuthServiceProvider).Assembly
        .GetManifestResourceStream("Larasharp.Framework.OAuth.Sql.sqlite.migrations.1_create_oauth_tables.sql")!);
    await sqliteDb.ExecuteAsync(SqlQuery.Raw((await schema.ReadToEndAsync()).Split("-- +migrate Down")[0]));
    var oauthServices = new ServiceCollection();
    oauthServices.AddSingleton<TimeProvider>(clock).AddSingleton<IDatabaseConnection>(sqliteDb).AddSingleton<PackageSqlFiles>()
        .AddSingleton<IDatabaseManager>(new DatabaseManager(new Dictionary<string, IDatabaseDriver> { ["sqlite"] = sqliteDriver }, sqliteOptions));
    oauthProvider.Register(oauthServices);
    await using var oauthRoot = oauthServices.BuildServiceProvider();
    await using var oauthScope = oauthRoot.CreateAsyncScope();
    var oauthClients = oauthScope.ServiceProvider.GetRequiredService<IOAuthClients>();
    var created = await oauthClients.CreateAsync(new NewOAuthClient("Smoke")
    {
        GrantTypes = [OAuthGrantTypes.ClientCredentials],
        Scopes = ["orders:read"],
    });
    Assert(created.Secret is not null && await oauthClients.FindAsync(created.Client.Id) is { IsConfidential: true }, "OAuth client failed");
}

var tenancyRoot = Directory.CreateTempSubdirectory("tenancy-aot-").FullName;
try
{
    Directory.CreateDirectory(Path.Combine(tenancyRoot, "database", "tenants"));
    File.Create(Path.Combine(tenancyRoot, "database", "tenants", "tenant_acme.sqlite")).Dispose();
    File.Create(Path.Combine(tenancyRoot, "central.sqlite")).Dispose();
    var tenancySettings = new Dictionary<string, string>
    {
        ["APP_NAME"] = "smoke", ["APP_ENV"] = "testing", ["DB_CONNECTION"] = "sqlite", ["DB_DATABASE"] = Path.Combine(tenancyRoot, "central.sqlite"),
        ["QUEUE_CONNECTION"] = "sync", ["CACHE_STORE"] = "array", ["FILESYSTEM_DISK"] = "array", ["FILESYSTEM_KEY"] = new string('a', 64),
        ["FILESYSTEM_URL"] = "https://files.example.test/", ["LOG_CHANNEL"] = "null", ["LOG_STACK"] = "null", ["LOG_LEVEL"] = "info",
        ["LOG_DAILY_DAYS"] = "7", ["MAIL_MAILER"] = "log", ["RATE_LIMIT_PER_MINUTE"] = "60", ["OTEL_ENABLED"] = "false",
        ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4317",
    };
    var application = ApplicationOptions.FromEnvironment(tenancySettings).Configure(config =>
    {
        config.Settings.Change<MailSettings>((mail, env) => mail with { Mailer = env.String("SMOKE_MAILER", "array") });
        config.Settings.Change<CookieDefaultsOptions>((cookies, _) => cookies with { Path = "/smoke" });
        config.Settings.Change<RateLimitOptions>((_, _) => new RateLimitOptions(120));
        config.Settings.Change<HashingOptions>((hashing, _) => hashing with { Verify = false });
        config.Settings.Change<BcryptOptions>((bcrypt, _) => bcrypt with { Rounds = 10 });
        config.Settings.Change<ArgonOptions>((argon, _) => argon with { Time = 2 });
    });
    Assert(application.Settings.Get<MailSettings>().Mailer == "array" && application.Settings.Get<CookieDefaultsOptions>().Path == "/smoke" && application.Settings.Get<RateLimitOptions>().PerMinute == 120 && !application.Settings.Get<HashingOptions>().Verify && application.Settings.Get<BcryptOptions>().Rounds == 10 && application.Settings.Get<ArgonOptions>().Time == 2, "Settings failed");
    var packages = Packages.All().Select(static provider => provider.GetType()).ToList();
    Assert(packages.Contains(typeof(OAuthServiceProvider)) && packages.IndexOf(typeof(TenancyServiceProvider)) < packages.IndexOf(typeof(CellsTenancyServiceProvider)), "Package list failed");
    var tenancyServices = new ServiceCollection();
    tenancyServices.AddLogging().AddSingleton<TimeProvider>(clock).AddSingleton(application)
        .AddSingleton<IHostEnvironment>(new SmokeEnvironment { ContentRootPath = tenancyRoot })
        .AddSingleton<Func<IServiceProvider, Func<Task>, Task>>(static (_, action) => action());
    new ContextServiceProvider().Register(tenancyServices);
    new SqliteDatabaseServiceProvider().Register(tenancyServices);
    new DatabaseServiceProvider().Register(tenancyServices);
    new TenancyServiceProvider().Register(tenancyServices);
    await using var tenancyProvider = tenancyServices.BuildServiceProvider();
    var central = tenancyProvider.GetRequiredService<IDatabaseManager>().CentralConnection();
    using var tables = new StreamReader(typeof(TenancyServiceProvider).Assembly
        .GetManifestResourceStream("Larasharp.Framework.Tenancy.Sql.sqlite.migrations.1_create_tenancy_tables.sql")!);
    await central.ExecuteAsync(SqlQuery.Raw((await tables.ReadToEndAsync()).Split("-- +migrate Down")[0]));
    var now = clock.Now();
    await central.ExecuteAsync($"INSERT INTO tenants VALUES ({Guid.CreateVersion7()}, {"acme"}, {"Acme"}, {"UTC"}, {"active"}, {"tenant_acme"}, {now}, {now})");
    var tenant = await tenancyProvider.GetRequiredService<ITenantStore>().FindByCodeAsync("acme");
    var tenancy = tenancyProvider.GetRequiredService<ITenancy>();
    var used = await tenancy.RunAsync(tenant!, static async scoped =>
    {
        var connection = scoped.GetRequiredService<IDatabaseConnection>();
        await connection.ExecuteAsync(SqlQuery.Raw("CREATE TABLE notes (id INTEGER PRIMARY KEY)"));
        return connection.Name;
    });
    Assert(used == "tenant:acme" && tenancy.Current is null, "Tenancy failed");

    var cellServices = new ServiceCollection();
    ICollection<ServiceDescriptor> cellDescriptors = cellServices;
    foreach (var service in tenancyServices.Where(static service => service.ServiceType != typeof(ApplicationOptions)))
        cellDescriptors.Add(service);
    cellServices.AddSingleton(ApplicationOptions.FromEnvironment(new Dictionary<string, string>(tenancySettings) { ["APP_INSTANCE"] = "cell-a" }))
        .AddSingleton<IHostApplicationLifetime, Microsoft.Extensions.Hosting.Internal.ApplicationLifetime>();
    Assert(await CellControl.RunAsync(["list"]) == 0, "Control tool failed");
    var cells = new CellsTenancyServiceProvider();
    cells.Register(cellServices);
    await using var cellProvider = cellServices.BuildServiceProvider();
    await cells.BootAsync(cellProvider, CancellationToken.None);
    var refusal = "";
    try
    {
        await cellProvider.GetRequiredService<ITenancy>().RunAsync(tenant!, static _ => Task.CompletedTask);
    }
    catch (InvalidOperationException error)
    {
        refusal = error.Message;
    }

    Assert(refusal == "Cells need PostgreSQL. Set DB_CONNECTION=pgsql.", "Cells failed: " + refusal);
}
finally
{
    Directory.Delete(tenancyRoot, recursive: true);
}

var mcpServices = new ServiceCollection();
new ValidationServiceProvider(assemblies: []).Register(mcpServices);
new McpServiceProvider().Register(mcpServices);
mcpServices.AddRequestValidator<EchoInput, EchoInputValidator>();
mcpServices.AddMcpServer("smoke", server => server.Json(EchoJson.Default).Tool<EchoTool>());
await using (var mcpProvider = mcpServices.BuildServiceProvider())
{
    var mcp = mcpProvider.Mcp("smoke");
    var fields = (await mcp.ListToolsAsync())[0].InputSchema.GetProperty("properties");
    var schema = fields.GetProperty("word");
    Assert(schema.GetProperty("maxLength").GetInt32() == 5 && schema.GetProperty("description").GetString() == "A word.", "MCP schema failed");
    Assert(fields.GetProperty("id").GetProperty("maxLength").GetInt32() == 26 && fields.GetProperty("others").GetProperty("items").GetProperty("minLength").GetInt32() == 26, "MCP ID schema failed");
    (await mcp.CallToolAsync("echo", "{\\"word\\":\\"hello\\",\\"tone\\":\\"very_loud\\",\\"id\\":\\"01arz3ndektsv4rrffq69g5fav\\"}")).AssertOk().AssertStructured("{\\"echoed\\":\\"hello\\",\\"tone\\":\\"very_loud\\",\\"id\\":\\"01arz3ndektsv4rrffq69g5fav\\"}");
    (await mcp.CallToolAsync("echo", "{\\"word\\":\\"too long\\",\\"tone\\":\\"calm\\",\\"id\\":\\"01arz3ndektsv4rrffq69g5fav\\"}")).AssertError().AssertSee("word: ");
    (await mcp.CallToolAsync("echo", "{\\"word\\":\\"hello\\",\\"id\\":\\"bad\\"}")).AssertError().AssertSee("id: ");
}
await BroadcastSmoke.RunAsync(clock);

var translatorDir = Path.Combine(Path.GetTempPath(), "larasharp-aot-sql-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(translatorDir, "database", "migrations", "pgsql"));
Directory.CreateDirectory(Path.Combine(translatorDir, "database", "queries", "pgsql"));
File.WriteAllText(Path.Combine(translatorDir, "database", "migrations", "pgsql", "20260101000001_users.sql"), "create table public.users (id bigint primary key, email text not null, active boolean not null);");
File.WriteAllText(Path.Combine(translatorDir, "database", "queries", "pgsql", "smoke.sql"), "select id, email from public.users where active is true order by id asc;");
var sqlReport = new SqlTranslator([new SqliteTranslationTarget()]).TranslateDirectory(translatorDir, "pgsql", ["sqlite"]);
Assert(sqlReport.Succeeded && File.ReadAllText(Path.Combine(translatorDir, "database", "queries", "sqlite", "smoke.sql")).Contains("ASC NULLS LAST", StringComparison.Ordinal), "SQL translation AOT failed");
Directory.Delete(translatorDir, recursive: true);
Console.WriteLine("AOT_SMOKE_OK");
[PackageList] static partial class Packages;
readonly struct AotTag; sealed class DeserClassTag; readonly struct DeserStructTag;
sealed record DeserDto(UlidId<DeserClassTag> U1, UlidId<DeserStructTag> U2, EntityId<DeserClassTag> E1, EntityId<DeserStructTag> E2, IntId<DeserClassTag> L1, IntId<DeserStructTag> L2, Dictionary<UlidId<DeserStructTag>, string> UMap, Dictionary<EntityId<DeserClassTag>, string> EMap, Dictionary<IntId<DeserStructTag>, string> LMap);
[JsonSerializable(typeof(UlidId<AotTag>)), JsonSerializable(typeof(EntityId<AotTag>)), JsonSerializable(typeof(IntId<AotTag>)), JsonSerializable(typeof(DeserDto))]
sealed partial class AotJson : JsonSerializerContext;

internal sealed record EchoInput([property: System.ComponentModel.Description("A word.")] string Word, EchoTone Tone, UlidId<AotTag> Id, IReadOnlyList<Ulid>? Others);

internal sealed record EchoOutput(string Echoed, EchoTone Tone, UlidId<AotTag> Id);

internal sealed class SmokeEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Testing";
    public string ApplicationName { get; set; } = "smoke";
    public required string ContentRootPath { get; set; }
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

internal enum EchoTone { Calm, VeryLoud }

[JsonSerializable(typeof(EchoInput))]
[JsonSerializable(typeof(EchoOutput))]
internal sealed partial class EchoJson : JsonSerializerContext;

internal sealed class EchoInputValidator : Validator<EchoInput>
{
    protected override void Rules(RuleBuilder<EchoInput> rules) => rules.Field(input => input.Word, "required|max:5");
}

[McpTool("echo", "Repeats a word.", ReadOnly = true)]
internal sealed class EchoTool : McpStructuredTool<EchoInput, EchoOutput>
{
    protected override Task<McpStructuredResult<EchoOutput>> HandleAsync(EchoInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<McpStructuredResult<EchoOutput>>(new EchoOutput(input.Word, input.Tone, input.Id));
}
"""
