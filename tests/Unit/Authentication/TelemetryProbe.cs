using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Tests.Unit.Authentication;

internal sealed class TelemetryProbe : IDisposable
{
    private readonly ActivityListener activityListener;
    private readonly MeterListener meterListener;

    public TelemetryProbe(string sourceName)
    {
        activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == sourceName,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = Activities.Enqueue,
        };
        ActivitySource.AddActivityListener(activityListener);

        meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == sourceName)
                    listener.EnableMeasurementEvents(instrument);
            },
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
            Counters.Enqueue((instrument.Name, measurement)));
        meterListener.Start();
    }

    public ConcurrentQueue<Activity> Activities { get; } = [];

    public ConcurrentQueue<(string Name, long Value)> Counters { get; } = [];

    public void Dispose()
    {
        meterListener.Dispose();
        activityListener.Dispose();
    }
}
