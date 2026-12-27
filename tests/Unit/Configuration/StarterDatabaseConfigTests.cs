using Larasharp.App.Config;
using Larasharp.Framework.Configuration;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>Verifies that the configuration file of a new application keeps every database setting.</summary>
public sealed class StarterDatabaseConfigTests
{
    [Fact]
    public void KeepsEveryPostgresSetting() => AssertKept(
        "DB_CONNECTION=pgsql DB_HOST=db.test DB_PORT=6543 DB_DATABASE=app DB_USERNAME=user DB_PASSWORD=pass",
        "DB_READ_HOSTS=a.test,b.test DB_STICKY=false DB_SSLMODE=Require DB_TIMEOUT=7 DB_MAX_POOL_SIZE=8 DB_REQUIRE_HISTORY_TRIGGERS=false");

    [Fact]
    public void KeepsEverySqliteSetting() => AssertKept(
        "DB_CONNECTION=sqlite DB_DATABASE=data/app.sqlite DB_FOREIGN_KEYS=false DB_BUSY_TIMEOUT=9",
        "DB_JOURNAL_MODE=DELETE DB_SYNCHRONOUS=FULL DB_SQLITE_DIR=data/customers");

    private static void AssertKept(string connection, string options)
    {
        var others = "APP_NAME=Test APP_ENV=local QUEUE_CONNECTION=sync CACHE_STORE=array FILESYSTEM_DISK=local "
            + $"FILESYSTEM_URL=https://localhost/files/ FILESYSTEM_KEY={new string('a', 64)} "
            + "LOG_CHANNEL=null LOG_STACK=daily LOG_LEVEL=info LOG_DAILY_DAYS=14 MAIL_MAILER=log RATE_LIMIT_PER_MINUTE=60 "
            + "OTEL_ENABLED=false OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317";
        var environment = $"{others} {connection} {options}".Split(' ').Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => pair[1]);
        var source = ApplicationOptions.FromEnvironment(environment);

        var config = new ApplicationOptionsBuilder(source);
        DatabaseConfig.Configure(config, config.Vars);

        Assert.NotSame(source.Database, config.Database);
        Assert.Equivalent(source.Database, config.Database, strict: true);
        Assert.Equal(source.Database.Password.Reveal(), config.Database.Password.Reveal());
    }
}
