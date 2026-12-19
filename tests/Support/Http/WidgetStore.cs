using Larasharp.Framework.Http.Exceptions;
using System.Collections.Concurrent;

namespace Larasharp.Tests.Support.Http;

/// <summary>In-memory state of the synthetic resource, with counters that prove handlers did or did not run.</summary>
internal sealed class WidgetStore
{
    private readonly ConcurrentDictionary<long, Widget> widgets = new();
    private long lastId;
    private int handled;

    public int Handled => handled;

    public TaskCompletionSource SlowGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource SlowStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IEnumerable<Widget> Ordered => widgets.Values.OrderBy(widget => widget.Id);

    public void CountHandled() => Interlocked.Increment(ref handled);

    public Widget Add(string name, int quantity, string? notes = null, IReadOnlyList<string>? tags = null)
    {
        var widget = new Widget(Interlocked.Increment(ref lastId), name, quantity, notes, tags ?? []);
        widgets[widget.Id] = widget;
        return widget;
    }

    public Widget Find(long id) => widgets.TryGetValue(id, out var widget) ? widget : throw HttpException.NotFound();

    public void Save(Widget widget) => widgets[widget.Id] = widget;
}
