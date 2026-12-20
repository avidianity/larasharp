using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Pagination;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Validation;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Larasharp.Tests.Support.Http;

/// <summary>Registers the test-only <c>/v1/test-*</c> routes. They exist only in the test host.</summary>
internal static class Widgets
{
    public static ApplicationBuilderOptions Setup(Action<HttpOptions>? options = null, Action<IServiceCollection>? services = null) => new()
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
        RootRoutes = TestRoutes.Map,
        RoutePrefix = "/v1",
        Routes = Map,
    };

    private static void Map(RouteGroupBuilder v1)
    {
        var widgets = v1.MapGroup("/test-widgets");
        widgets.MapGet("/", (PageQuery page, WidgetStore store, MessageCatalog messages) =>
            TypedResults.Ok(PageFactory.Of(store.Ordered, widget => widget.Id, page, messages)));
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
