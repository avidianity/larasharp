using System.Diagnostics;
using System.Globalization;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaDistributedContextPropagator : DistributedContextPropagator
{
    internal const string SlotHeaderName = "X-Larasharp-Tia-Slot";

    [ThreadStatic]
    private static long pendingExtractedSlot;

    private readonly DistributedContextPropagator inner;
    private readonly IReadOnlyCollection<string> fields;

    internal TiaDistributedContextPropagator(DistributedContextPropagator inner)
    {
        this.inner = inner;
        var list = new List<string>(inner.Fields.Count + 1);
        list.AddRange(inner.Fields);
        if (!list.Contains(SlotHeaderName, StringComparer.OrdinalIgnoreCase))
            list.Add(SlotHeaderName);
        fields = list;
    }

    internal DistributedContextPropagator Inner => inner;

    public override IReadOnlyCollection<string> Fields => fields;

    internal static long ConsumePendingExtractedSlot()
    {
        var value = pendingExtractedSlot;
        pendingExtractedSlot = 0;
        return value;
    }

    public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter)
    {
        inner.Inject(activity, carrier, setter);
        if (setter is null)
            return;

        if (TiaRuntime.Current?.TryGetCurrentScopeSlot() is { } slotId)
            setter(carrier, SlotHeaderName, slotId.ToString(CultureInfo.InvariantCulture));
    }

    public override void ExtractTraceIdAndState(
        object? carrier,
        PropagatorGetterCallback? getter,
        out string? traceId,
        out string? traceState)
    {
        inner.ExtractTraceIdAndState(carrier, getter, out traceId, out traceState);
        pendingExtractedSlot = 0;

        if (getter is null)
            return;

        getter(carrier, SlotHeaderName, out var rawSlot, out _);
        if (!string.IsNullOrWhiteSpace(rawSlot)
            && long.TryParse(rawSlot, NumberStyles.Integer, CultureInfo.InvariantCulture, out var slotId)
            && slotId > 0)
        {
            pendingExtractedSlot = slotId;
        }
    }

    public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(
        object? carrier,
        PropagatorGetterCallback? getter) =>
        inner.ExtractBaggage(carrier, getter);
}
