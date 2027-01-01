using System.Reflection;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Console;
using Larasharp.Framework.Context;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Events;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Http.Controllers;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Process;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Architecture.Boundaries;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class PackageDependencyTests
{
    [Fact]
    public void CorePackagesDoNotReferenceHeavyThirdPartyDrivers()
    {
        AssertNoClosureReference(typeof(CacheStore).Assembly, "Npgsql", "StackExchange.Redis", "Larasharp.Database", "Larasharp.Redis");
        AssertNoClosureReference(typeof(StorageDisk).Assembly, "Azure.Storage.Blobs");
        AssertNoClosureReference(typeof(QueueManager).Assembly, "Npgsql", "StackExchange.Redis", "Larasharp.Database", "Larasharp.Redis");
        AssertNoClosureReference(typeof(EventDispatcher).Assembly, "Npgsql", "StackExchange.Redis", "Larasharp.Database", "Larasharp.Redis", "Larasharp.Broadcasting");
        AssertNoClosureReference(typeof(BroadcastManager).Assembly, "Npgsql", "StackExchange.Redis", "Azure.Storage.Blobs", "Larasharp.Database", "Larasharp.Redis", "OpenTelemetry");
        AssertNoClosureReference(typeof(Scheduler).Assembly, "Npgsql", "StackExchange.Redis", "Larasharp.Database", "Larasharp.Redis");
        AssertNoClosureReference(typeof(CommandRegistry).Assembly,
            "Npgsql", "StackExchange.Redis", "Larasharp.Database", "Larasharp.Redis",
            "Larasharp.Queue", "Larasharp.Scheduling", "Larasharp.Events");
        AssertNoClosureReference(typeof(ContextRepository).Assembly,
            "Npgsql", "StackExchange.Redis", "Azure.*", "OpenTelemetry",
            "Larasharp.Database", "Larasharp.Redis", "Larasharp.Http");
        AssertNoClosureReference(typeof(Encrypter).Assembly, "Npgsql", "StackExchange.Redis", "Azure.*", "OpenTelemetry", "Larasharp.Database", "Larasharp.Redis", "Larasharp.Http");
        AssertNoClosureReference(typeof(HashManager).Assembly,
            "Npgsql", "StackExchange.Redis", "Azure.*", "OpenTelemetry",
            "Larasharp.Database", "Larasharp.Redis", "Larasharp.Http");
        AssertNoClosureReference(typeof(AuthManager).Assembly,
            "Npgsql", "StackExchange.Redis", "Azure.*", "OpenTelemetry",
            "Larasharp.Database", "Larasharp.Redis", "Larasharp.Authentication.Jwt");
        AssertNoClosureReference(typeof(JwtTokenService).Assembly,
            "Npgsql", "StackExchange.Redis", "Azure.*", "OpenTelemetry",
            "Larasharp.Database", "Larasharp.Redis");
        AssertNoClosureReference(typeof(ProcessFactory).Assembly,
            "Npgsql", "StackExchange.Redis", "Azure.*", "OpenTelemetry",
            "Larasharp.Database", "Larasharp.Redis", "Larasharp.Http");
    }

    [Fact]
    public void LoggingMailAndNotificationsRemainDecoupledFromTelemetryAuthorizationAndStorage()
    {
        AssertNoClosureReference(typeof(Log).Assembly,
            "Larasharp.Authorization", "Larasharp.Telemetry", "OpenTelemetry", "OpenTelemetry.Exporter.OpenTelemetryProtocol");
        AssertNoClosureReference(typeof(MailManager).Assembly,
            "Larasharp.Logging", "Larasharp.Authorization", "Larasharp.Telemetry", "OpenTelemetry",
            "Npgsql", "StackExchange.Redis", "Larasharp.Database");
        AssertNoClosureReference(typeof(Notifier).Assembly,
            "Larasharp.Logging", "Larasharp.Authorization", "Larasharp.Telemetry", "OpenTelemetry",
            "Npgsql", "StackExchange.Redis", "Larasharp.Database");
    }

    [Fact]
    public void McpStaysOptional()
    {
        AssertNoClosureReference(typeof(Larasharp.Framework.Bootstrap.ApplicationServices).Assembly, "ModelContextProtocol*", "Larasharp.Mcp");
        AssertNoClosureReference(typeof(Larasharp.Framework.Testing.CacheFake).Assembly, "ModelContextProtocol*", "Larasharp.Mcp");
        AssertNoClosureReference(typeof(Larasharp.Framework.Mcp.McpServiceProvider).Assembly,
            "Npgsql", "StackExchange.Redis", "Larasharp.Database", "Larasharp.Redis", "Larasharp.Authentication.Jwt", "Larasharp.Bootstrap");
    }

    [Fact]
    public void HttpAndRedisPackagesRemainDecoupled()
    {
        AssertNoClosureReference(typeof(Controller).Assembly, "StackExchange.Redis", "Larasharp.Queue", "Larasharp.Redis", "Npgsql", "Microsoft.Data.Sqlite");
        AssertNoClosureReference(typeof(RedisServiceProvider).Assembly, "Larasharp.Http", "Npgsql", "Microsoft.Data.Sqlite");
        AssertNoClosureReference(typeof(Larasharp.Framework.Database.DatabaseConnection).Assembly,
            "Larasharp.Validation", "Larasharp.Http", "FluentValidation", "Microsoft.Data.Sqlite", "Larasharp.Database.Sqlite");
    }

    [Fact]
    public void OAuthStaysOptionalAndIndependentOfOptionalDrivers()
    {
        AssertNoClosureReference(typeof(Larasharp.Framework.Bootstrap.ApplicationServices).Assembly, "Larasharp.OAuth");
        AssertNoClosureReference(typeof(Larasharp.Framework.OAuth.OAuthServiceProvider).Assembly,
            "Microsoft.Data.Sqlite", "StackExchange.Redis", "Larasharp.Database.Sqlite", "Larasharp.Bootstrap");
    }

    [Fact]
    public void TenancyStaysOptionalAndIndependentOfOptionalDrivers()
    {
        AssertNoClosureReference(typeof(Larasharp.Framework.Bootstrap.ApplicationServices).Assembly, "Larasharp.Tenancy");
        AssertNoClosureReference(typeof(Larasharp.Framework.Testing.CacheFake).Assembly, "Larasharp.Tenancy");
        AssertNoClosureReference(typeof(Larasharp.Framework.Tenancy.TenancyServiceProvider).Assembly,
            "Microsoft.Data.Sqlite", "StackExchange.Redis", "Larasharp.Database.Sqlite", "Larasharp.Bootstrap");
    }

    /// <summary>A cell must not be able to start containers or to move tenants, so it does not know the tools that do.</summary>
    [Fact]
    public void CellsStayOptionalAndIndependentOfTheirTools()
    {
        string[] tools = ["Larasharp.Tenancy.Cells.Router", "Larasharp.Tenancy.Cells.Control", "Larasharp.Process", "Yarp.ReverseProxy", "pgsqlparser"];
        string[] optional = ["Microsoft.Data.Sqlite", "StackExchange.Redis", "Larasharp.Database.Sqlite", "Larasharp.OAuth", "Larasharp.Bootstrap"];
        AssertNoClosureReference(typeof(Larasharp.Framework.Tenancy.CellsTenancyServiceProvider).Assembly, [.. tools, .. optional]);
        foreach (var type in new[] { typeof(Larasharp.Framework.Tenancy.TenancyServiceProvider), typeof(Larasharp.App.Bootstrap.Application) })
            AssertNoClosureReference(type.Assembly, "Larasharp.Tenancy.Cells", "Larasharp.Tenancy.Cells.Router", "Larasharp.Tenancy.Cells.Control");
        AssertNoClosureReference(Assembly.Load("Larasharp.Tenancy.Cells.Router"), "Larasharp.Tenancy.Cells.Control", "Larasharp.Process", "pgsqlparser", "Larasharp.Bootstrap");
        AssertNoClosureReference(typeof(Larasharp.Framework.Tenancy.CellControl).Assembly, "Larasharp.Tenancy.Cells.Router", "Yarp.ReverseProxy", "Larasharp.Bootstrap");
    }

    /// <summary>The router is a program of its own. An application that references it by mistake must not turn into a router.</summary>
    [Fact]
    public void ApplicationNeverRegistersTheRouterByItself() => Assert.DoesNotContain(
        Assembly.Load("Larasharp.Tenancy.Cells.Router").GetCustomAttributesData(),
        static attribute => attribute.AttributeType.IsGenericType && attribute.AttributeType.GetGenericTypeDefinition() == typeof(PackageProviderAttribute<>));

    [Fact]
    public void SqlTranslationStaysOptionalAndIndependentOfRuntimeDrivers()
    {
        var translation = typeof(Larasharp.Framework.Database.SqlTranslation).Assembly;
        foreach (var core in new[]
        {
            typeof(Larasharp.Framework.Bootstrap.ApplicationServices).Assembly,
            typeof(Larasharp.Framework.Testing.CacheFake).Assembly,
            typeof(Larasharp.Framework.Database.DatabaseConnection).Assembly,
        })
        {
            AssertNoClosureReference(core, "Larasharp.Database.Translation", "pgsqlparser");
        }
        AssertNoClosureReference(translation, "Npgsql", "Microsoft.Data.Sqlite", "Larasharp.Database", "Larasharp.Database.Sqlite", "Larasharp.Bootstrap", "Larasharp.Console", "Larasharp.Foundation");
    }

    [Fact]
    public void TestingRemainsFreeOfRunnerAndTestFrameworkDependencies()
    {
        AssertNoClosureReference(typeof(Larasharp.Framework.Testing.CacheFake).Assembly,
            "Larasharp.Testing.Runner", "Microsoft.Testing.Platform", "xunit*");
    }

    private static void AssertNoClosureReference(Assembly root, params string[] forbidden)
    {
        ForbiddenNames.AssertReal(forbidden);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var references = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<Assembly>([root]);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current.GetName().Name!))
                continue;
            foreach (var reference in current.GetReferencedAssemblies())
            {
                if (reference.Name is null)
                    continue;
                references.Add(reference.Name);
                if (reference.Name.StartsWith("Larasharp.", StringComparison.Ordinal))
                    queue.Enqueue(Assembly.Load(reference));
            }
        }

        foreach (var blocked in forbidden)
        {
            if (blocked.EndsWith('*', StringComparison.Ordinal))
            {
                var prefix = blocked[..^1];
                Assert.DoesNotContain(references, name => name.StartsWith(prefix, StringComparison.Ordinal));
            }
            else
            {
                Assert.DoesNotContain(blocked, references);
            }
        }
    }
}
