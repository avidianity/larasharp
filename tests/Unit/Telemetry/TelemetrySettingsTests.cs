using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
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

    [Fact]
    public async Task ForceFlushFlushesInitializedLoggerGuardsConcurrentDisposeAndHonorsStopCancellation()
    {
        var token = TestContext.Current.CancellationToken;
        using var telemetry = new TelemetryProvider(new TelemetryOptions(false, new Uri("http://127.0.0.1:4317")));
        var logger = telemetry.Logger;
        Assert.NotNull(logger);
        Assert.True(telemetry.ForceFlush(100));
        Assert.True(telemetry.TryForceFlush(100));

        // Concurrent TryForceFlush + Dispose never throws ObjectDisposedException.
        using var concurrent = new TelemetryProvider(new TelemetryOptions(false, new Uri("http://127.0.0.1:4317")));
        _ = concurrent.Logger;
        await Task.WhenAll(
            Task.Run(() => concurrent.TryForceFlush(100), token),
            Task.Run(() => concurrent.Dispose(), token));
        Assert.False(concurrent.TryForceFlush(100));
        Assert.Throws<ArgumentOutOfRangeException>(() => concurrent.TryForceFlush(-1));

        // StopAsync returns promptly when cancellationToken is already cancelled.
        var module = new TelemetryServiceProvider();
        using var stopProvider = new TelemetryProvider(new TelemetryOptions(false, new Uri("http://127.0.0.1:4317")));
        await using var services = new ServiceCollection().AddSingleton(stopProvider).BuildServiceProvider();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await module.StopAsync(services, cancelled.Token);
    }

    [Theory]
    [InlineData("http://collector:4318", "traces", "http://collector:4318/v1/traces")]
    [InlineData("http://collector:4318/", "metrics", "http://collector:4318/v1/metrics")]
    [InlineData("http://collector:4318/otlp", "logs", "http://collector:4318/otlp/v1/logs")]
    [InlineData("http://collector:4318/otlp/", "traces", "http://collector:4318/otlp/v1/traces")]
    [InlineData("https://collector/otlp?tenant=a", "metrics", "https://collector/otlp/v1/metrics?tenant=a")]
    [InlineData("http://collector:4318/v1/traces", "traces", "http://collector:4318/v1/traces")]
    [InlineData("http://collector:4318/custom/v1/metrics", "metrics", "http://collector:4318/custom/v1/metrics")]
    [InlineData("http://collector:4318/v1/logs/", "logs", "http://collector:4318/v1/logs/")]
    public void HttpProtobufEndpointsAppendTheSignalPathUnlessAlreadyExplicit(string endpoint, string signal, string expected)
    {
        Assert.Equal(new Uri(expected), TelemetryProvider.ResolveEndpoint(new Uri(endpoint), OtlpExportProtocol.HttpProtobuf, signal));
    }

    [Fact]
    public void GrpcEndpointsAreUsedAsConfigured()
    {
        var endpoint = new Uri("http://collector:4317");
        Assert.Same(endpoint, TelemetryProvider.ResolveEndpoint(endpoint, OtlpExportProtocol.Grpc, "traces"));
    }

    [Fact]
    public void ConfiguresEachSignalExporterWithItsOwnHttpProtobufEndpoint()
    {
        var endpoints = new List<Uri>();
        var settings = new TelemetrySettings { Protocol = OtlpExportProtocol.HttpProtobuf };
        using var telemetry = new TelemetryProvider(
            new TelemetryOptions(true, new Uri("http://127.0.0.1:4318")),
            "probe",
            null,
            null,
            settings,
            sources: null,
            exporter => endpoints.Add(exporter.Endpoint));
        Assert.NotNull(telemetry.Logger);

        Assert.Equal(
            [
                new Uri("http://127.0.0.1:4318/v1/traces"),
                new Uri("http://127.0.0.1:4318/v1/metrics"),
                new Uri("http://127.0.0.1:4318/v1/logs"),
            ],
            endpoints);
    }

    [Fact]
    public void SuppressionScopesNestAndRestoreThePreviousState()
    {
        Assert.False(TelemetrySuppression.IsActive);
        using (TelemetrySuppression.Begin())
        {
            Assert.True(TelemetrySuppression.IsActive);
            using (TelemetrySuppression.Begin())
                Assert.True(TelemetrySuppression.IsActive);
            Assert.True(TelemetrySuppression.IsActive);
        }
        Assert.False(TelemetrySuppression.IsActive);
    }

    [Fact]
    public void ReadsDefaultsAndAllowsOverridesInSettingsStore()
    {
        var store = new SettingsStore(new Dictionary<string, string>());
        var defaults = store.Get<TelemetryOptions>();
        Assert.False(defaults.Enabled);
        Assert.Equal(TelemetryOptions.DefaultEndpoint, defaults.Endpoint);
        defaults.Check(new ServiceCollection().BuildServiceProvider());

        store.Change<TelemetryOptions>((telemetry, _) => telemetry with
        {
            Enabled = true,
            Endpoint = new Uri("https://collector.example.test:4318"),
        });
        var changed = store.Get<TelemetryOptions>();
        changed.Check(new ServiceCollection().BuildServiceProvider());
        Assert.True(changed.Enabled);
        Assert.Equal(new Uri("https://collector.example.test:4318"), changed.Endpoint);
    }

    [Theory]
    [InlineData("OTEL_ENABLED", "yes", "OTEL_ENABLED must be true or false.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "not a uri", "OTEL_EXPORTER_OTLP_ENDPOINT must be an absolute URL.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "/relative", "OTEL_EXPORTER_OTLP_ENDPOINT must be an http or https URL without credentials, query string, or fragment.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "ftp://example.test", "OTEL_EXPORTER_OTLP_ENDPOINT must be an http or https URL without credentials, query string, or fragment.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "https://user:pass@example.test", "OTEL_EXPORTER_OTLP_ENDPOINT must be an http or https URL without credentials, query string, or fragment.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "https://example.test/?key=value", "OTEL_EXPORTER_OTLP_ENDPOINT must be an http or https URL without credentials, query string, or fragment.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "https://example.test/#fragment", "OTEL_EXPORTER_OTLP_ENDPOINT must be an http or https URL without credentials, query string, or fragment.")]
    public void RejectsInvalidTelemetrySettingsWithoutLeakingSecrets(string key, string value, string message)
    {
        var store = new SettingsStore(new Dictionary<string, string> { [key] = value });
        var error = Assert.Throws<InvalidDataException>(() =>
            store.Get<TelemetryOptions>().Check(new ServiceCollection().BuildServiceProvider()));
        Assert.Equal(message, error.Message);
        Assert.DoesNotContain("pass", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsNullOrRelativeEndpointInCheck()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        Assert.Equal("OTEL_EXPORTER_OTLP_ENDPOINT is required.",
            Assert.Throws<InvalidDataException>(() => new TelemetryOptions(true, null!).Check(services)).Message);
        Assert.Equal("OTEL_EXPORTER_OTLP_ENDPOINT must be an http or https URL without credentials, query string, or fragment.",
            Assert.Throws<InvalidDataException>(() => new TelemetryOptions(true, new Uri("/relative", UriKind.Relative)).Check(services)).Message);
    }
}
