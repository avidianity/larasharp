using System.Diagnostics;
using Larasharp.Framework.Support;
using OpenTelemetry;

namespace Larasharp.Framework.Telemetry;

/// <summary>Drops spans started inside a <see cref="TelemetrySuppression"/> scope so their tags are never exported.</summary>
internal sealed class SuppressedActivityProcessor : BaseProcessor<Activity>
{
    public override void OnStart(Activity data)
    {
        if (!TelemetrySuppression.IsActive)
            return;

        data.IsAllDataRequested = false;
        data.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
    }
}
