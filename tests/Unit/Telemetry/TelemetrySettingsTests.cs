using Larasharp.Framework.Configuration;
using Larasharp.Framework.Telemetry;
using OpenTelemetry.Exporter;
using Xunit;

namespace Larasharp.Tests.Unit.Telemetry;

public sealed class TelemetrySettingsTests
{
    [Fact]
    public void ConfiguresSourcesMetersAttributesHeadersAndGuards()
    {
        var settings = new TelemetrySettings
        {
            Protocol = OtlpExportProtocol.HttpProtobuf,
            ServiceVersion = "3.2.1",
        }
            .AddSource(" Billing.Traces ")
            .AddMeter(" Billing.Metrics ")
            .AddResourceAttribute(" service.namespace ", "payments")
            .AddHeader(" Authorization ", "Basic dXNlcjpwYXNz==");

        Assert.Equal(OtlpExportProtocol.HttpProtobuf, settings.Protocol);
        Assert.Equal("3.2.1", settings.ServiceVersion);
        Assert.Equal(["Billing.Traces"], settings.Sources);
        Assert.Equal(["Billing.Metrics"], settings.Meters);
        Assert.Equal("payments", settings.ResourceAttributes["service.namespace"]);
        Assert.Equal("Basic dXNlcjpwYXNz==", settings.Headers["Authorization"]);
        Assert.Equal("Authorization=Basic dXNlcjpwYXNz==", settings.FormatHeaders());

        Assert.Null(new TelemetrySettings().FormatHeaders());

        Assert.Throws<ArgumentException>(() => settings.AddSource(" "));
        Assert.Throws<ArgumentException>(() => settings.AddMeter(" "));
        Assert.Throws<ArgumentException>(() => settings.AddResourceAttribute(" ", "x"));
        Assert.Throws<ArgumentNullException>(() => settings.AddResourceAttribute("k", null!));
        Assert.Throws<ArgumentException>(() => settings.AddHeader(" ", "v"));
        Assert.Throws<ArgumentNullException>(() => settings.AddHeader("k", null!));
        Assert.Throws<ArgumentException>(() => settings.AddHeader("bad=name", "v"));
        Assert.Throws<ArgumentException>(() => settings.AddHeader("bad,name", "v"));
        Assert.Throws<ArgumentException>(() => settings.AddHeader("name", "bad,value"));
        Assert.Throws<ArgumentException>(() => settings.AddHeader("name", "bad\nvalue"));
        Assert.Throws<ArgumentException>(() => settings.AddHeader("name", "bad\rvalue"));
    }

    [Fact]
    public async Task ServiceProviderPreservesCustomProviderFlushesOnStopAndValidatesNulls()
    {
        var module = new TelemetryServiceProvider();
        Assert.Throws<ArgumentNullException>(() => module.Register(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => module.BootAsync(null!, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentNullException>(() => module.StopAsync(null!, TestContext.Current.CancellationToken));

        using var custom = new TelemetryProvider(new TelemetryOptions(false, new Uri("http://127.0.0.1:4317")));
        var services = new ServiceCollection();
        services.AddSingleton(custom);
        module.Register(services);
        await using (var provider = services.BuildServiceProvider())
        {
            Assert.Same(custom, provider.GetRequiredService<TelemetryProvider>());
            await module.BootAsync(provider, TestContext.Current.CancellationToken);
            await module.StopAsync(provider, TestContext.Current.CancellationToken);
        }

        await using var empty = new ServiceCollection().BuildServiceProvider();
        await module.StopAsync(empty, TestContext.Current.CancellationToken);
    }
}
