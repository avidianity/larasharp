using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Process;
using Larasharp.Framework.Process.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Process;

public sealed class ProcessProviderAndTelemetryTests
{
    [Fact]
    public async Task RegistersSingletonsViaServiceProviderAndApplicationServices()
    {
        var providerModule = new ProcessServiceProvider();
        Assert.Throws<ArgumentNullException>(() => providerModule.Register(null!));

        var services = new ServiceCollection();
        providerModule.Register(services);

        await using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<IProcessRunner>();
        var factory = provider.GetRequiredService<IProcessFactory>();

        Assert.IsType<SystemProcessRunner>(runner);
        Assert.IsType<ProcessFactory>(factory);
        Assert.Same(factory, new ApplicationServices(provider).Process);
    }

    [Fact]
    public async Task EmitsTelemetrySpansAndMetricsWithoutRecordingSecrets()
    {
        const string secretArg = "super-secret-arg-9942";
        const string secretEnv = "super-secret-env-9942";
        const string secretStdin = "super-secret-stdin-9942";

        var token = TestContext.Current.CancellationToken;
        using var probe = new ProcessTelemetryProbe();
        var factory = new ProcessFactory(new SystemProcessRunner());

        var ok = await factory
            .Env(new Dictionary<string, string?> { ["SECRET_TOKEN"] = secretEnv })
            .Input(secretStdin)
            .RunAsync("dotnet", ["--version"], cancellationToken: token);
        Assert.True(ok.Successful);

        var failed = await factory
            .Env(new Dictionary<string, string?> { ["SECRET_TOKEN"] = secretEnv })
            .Input(secretStdin)
            .RunAsync("dotnet", ["--nonexistent-flag", secretArg], cancellationToken: token);
        Assert.True(failed.Failed);

        var sleepCommand = OperatingSystem.IsWindows()
            ? $"ping -n 31 127.0.0.1 >nul & rem {secretArg}"
            : $"sleep 30 # {secretArg}";
        await Assert.ThrowsAsync<ProcessTimedOutException>(() =>
            factory.Timeout(TimeSpan.FromMilliseconds(200)).RunAsync(sleepCommand, cancellationToken: token));

        Assert.Contains(probe.Spans, span => span.DisplayName == "process.execute" && span.Status != ActivityStatusCode.Error);
        Assert.Contains(probe.Spans, span => span.DisplayName == "process.execute" && span.Status == ActivityStatusCode.Error);
        Assert.Contains("dotnet", probe.Executions);
        Assert.Contains("dotnet", probe.Failures);
        Assert.NotEmpty(probe.Durations);

        foreach (var span in probe.Spans)
            AssertSpanExcludesSecrets(span, secretArg, secretEnv, secretStdin);
    }

    private static void AssertSpanExcludesSecrets(Activity span, string secretArg, string secretEnv, string secretStdin)
    {
        string[] candidates =
        [
            span.DisplayName,
            span.StatusDescription ?? "",
            .. span.TagObjects.Select(tag => tag.Value?.ToString() ?? ""),
        ];

        foreach (var text in candidates)
        {
            Assert.DoesNotContain(secretArg, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secretEnv, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secretStdin, text, StringComparison.Ordinal);
        }
    }

    private sealed class ProcessTelemetryProbe : IDisposable
    {
        private readonly ActivityListener traces;
        private readonly MeterListener metrics = new();

        public ProcessTelemetryProbe()
        {
            traces = new ActivityListener
            {
                ShouldListenTo = source => source.Name == ProcessTelemetry.SourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = Spans.Add,
            };
            ActivitySource.AddActivityListener(traces);

            metrics.InstrumentPublished = OnInstrumentPublished;
            metrics.SetMeasurementEventCallback<long>(OnLongMeasurement);
            metrics.SetMeasurementEventCallback<double>(OnDoubleMeasurement);
            metrics.Start();
        }

        public ConcurrentBag<Activity> Spans { get; } = [];
        public ConcurrentBag<string> Executions { get; } = [];
        public ConcurrentBag<string> Failures { get; } = [];
        public ConcurrentBag<double> Durations { get; } = [];

        public void Dispose()
        {
            metrics.Dispose();
            traces.Dispose();
        }

        private static void OnInstrumentPublished(Instrument instrument, MeterListener listener)
        {
            if (instrument.Meter.Name == ProcessTelemetry.SourceName)
                listener.EnableMeasurementEvents(instrument);
        }

        private void OnLongMeasurement(
            Instrument instrument,
            long measurement,
            ReadOnlySpan<KeyValuePair<string, object?>> tags,
            object? state)
        {
            var executable = FindTag(tags, "process.executable");
            if (instrument.Name == "process.executions")
                Executions.Add(executable);
            else if (instrument.Name == "process.failures")
                Failures.Add(executable);
        }

        private void OnDoubleMeasurement(
            Instrument instrument,
            double measurement,
            ReadOnlySpan<KeyValuePair<string, object?>> tags,
            object? state)
        {
            if (instrument.Name == "process.duration")
                Durations.Add(measurement);
        }

        private static string FindTag(ReadOnlySpan<KeyValuePair<string, object?>> tags, string key)
        {
            foreach (var pair in tags)
            {
                if (pair.Key == key)
                    return pair.Value?.ToString() ?? "";
            }

            return "";
        }
    }
}
