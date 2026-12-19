using System.Collections.Concurrent;
using System.Threading.Channels;
using Larasharp.Host.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Larasharp.Tests.Http;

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

/// <summary>A scoped service that records its disposal, to prove request scopes are cleaned up.</summary>
internal sealed class ScopeProbe(Channel<ScopeProbe> disposed) : IDisposable
{
    public void Dispose() => disposed.Writer.TryWrite(this);
}

/// <summary>Registers the test-only <c>/v1/test-*</c> routes. They exist only in the test host.</summary>
internal static class Widgets
{
    public static ApiSetup Setup(Action<HttpOptions>? options = null, Action<IServiceCollection>? services = null) => new()
    {
        Options = options,
        Services = collection =>
        {
            collection.AddSingleton(new WidgetStore());
            collection.AddSingleton(Channel.CreateUnbounded<ScopeProbe>());
            collection.AddScoped(provider => new ScopeProbe(provider.GetRequiredService<Channel<ScopeProbe>>()));
            collection.AddRequestValidator(new CreateWidgetValidator());
            collection.AddRequestValidator(new WidgetPartValidator());
            collection.AddRequestValidator(new UpdateWidgetValidator());
            collection.AddRequestValidator(new ChargeValidator());
            services?.Invoke(collection);
        },
        Routes = Map,
    };

    private static void Map(RouteGroupBuilder v1)
    {
        var widgets = v1.MapGroup("/test-widgets");
        widgets.MapGet("/", (PageQuery page, WidgetStore store, Messages messages) =>
            TypedResults.Ok(Page.Of(store.Ordered, widget => widget.Id, page, messages)));
        widgets.MapPost("/", Create).Idempotent();
        widgets.MapGet("/{widget:long:min(1)}", (long widget, WidgetStore store) => TypedResults.Ok(store.Find(widget)));
        widgets.MapPatch("/{widget:long:min(1)}", Update);
        v1.MapPost("/test-charges", (Charge charge, WidgetStore store) =>
        {
            store.CountHandled();
            throw HttpException.BadGateway();
        }).Idempotent(required: true);
        v1.MapPost("/test-sign-ins", () => TypedResults.NoContent()).Throttle(RateLimitDefaults.SignIn);
        v1.MapGet("/test-failures/{status:int}", Fail);
        v1.MapGet("/test-slow", async (WidgetStore store) =>
        {
            store.SlowStarted.TrySetResult();
            await store.SlowGate.Task.ConfigureAwait(false);
            return TypedResults.Ok(new Widget(0, "slow", 1, null, []));
        });
        v1.MapGet("/test-scope", (ScopeProbe probe) => TypedResults.Ok(probe.GetHashCode()));
    }

    private static Created<Widget> Create(CreateWidget input, WidgetStore store)
    {
        store.CountHandled();
        var widget = store.Add(input.Name!, input.Quantity!.Value, input.Notes, input.Tags);
        return TypedResults.Created("/v1/test-widgets/" + widget.Id, widget);
    }

    private static Ok<Widget> Update(long widget, UpdateWidget input, WidgetStore store)
    {
        store.CountHandled();
        var current = store.Find(widget);
        var updated = current with
        {
            Name = input.Name.IsSet ? input.Name.Value! : current.Name,
            Notes = input.Notes.IsSet ? input.Notes.Value : current.Notes,
            Quantity = input.Quantity.IsSet ? input.Quantity.Value : current.Quantity,
        };
        store.Save(updated);
        return TypedResults.Ok(updated);
    }

    private static Ok<Widget> Fail(int status) => throw (status switch
    {
        401 => HttpException.Unauthenticated(),
        403 => HttpException.Forbidden(),
        404 => HttpException.NotFound(),
        409 => HttpException.Conflict(),
        422 => HttpException.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["name"] = ["The name field is required."],
            ["parts.0.sku"] = ["The sku field is required.", "The sku field format is invalid."],
        }),
        429 => HttpException.TooManyRequests(TimeSpan.FromSeconds(30)),
        502 => HttpException.BadGateway(),
        503 => HttpException.ServiceUnavailable(TimeSpan.FromSeconds(120)),
        _ => new InvalidOperationException("Sensitive detail: SELECT secret FROM vault"),
    });
}
