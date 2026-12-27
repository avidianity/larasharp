using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Support.Core;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using Xunit;

namespace Larasharp.Tests.Architecture;

/// <summary>A source that no package registers would never be exported, and nothing else would tell.</summary>
public sealed class TelemetrySourceTests
{
    /// <summary>The error counter gets its meter from the container, so no static field has it. Add the name of every other such meter here.</summary>
    private const string HttpMeter = "Larasharp.Http";

    [Fact]
    public void EverySourceAndMeterOfTheFrameworkIsRegistered()
    {
        using var fixture = new Fixture();
        var services = new ServiceCollection();
        IServiceProviderModule[] optional =
            [new HttpServiceProvider(null), new ConsoleServiceProvider(typeof(Application).Assembly), new McpServiceProvider(), new TenancyServiceProvider()];
        FrameworkProviders.Register(services, fixture.Config, Application.Configure(), optional);
        var registered = services.Where(static service => service.ServiceType == typeof(TelemetrySource))
            .Select(static service => ((TelemetrySource)service.ImplementationInstance!).Name).ToArray();

        string[] own = [.. Directory.EnumerateFiles(AppContext.BaseDirectory, "Larasharp.*.dll").SelectMany(ReadNames).Append(HttpMeter).Distinct().Order(StringComparer.Ordinal)];

        Assert.Contains("Larasharp.Database", own);
        Assert.Equal(own, registered.Where(static name => name.StartsWith("Larasharp.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["Azure.Core.Http", "Azure.Storage.Blobs.*", "Npgsql"],
            registered.Where(static name => !name.StartsWith("Larasharp.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    private static IEnumerable<string> ReadNames(string path)
    {
        if (Path.GetFileName(path).StartsWith("Larasharp.Tests.", StringComparison.Ordinal))
            return [];
        return Assembly.LoadFrom(path).GetTypes()
            .SelectMany(static type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(static field => !field.DeclaringType!.ContainsGenericParameters)
            .Select(static field => field.FieldType == typeof(ActivitySource) ? ((ActivitySource)field.GetValue(null)!).Name
                : field.FieldType == typeof(Meter) ? ((Meter)field.GetValue(null)!).Name
                : null)
            .OfType<string>();
    }
}
