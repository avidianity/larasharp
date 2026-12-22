using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Events;

internal static class ListenerTypes
{
    private static readonly ConcurrentDictionary<Type, IEventInvoker> Invokers = new();

    public static IEnumerable<Type> EventsOf(Type type) =>
        type.GetInterfaces()
            .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IListener<>))
            .Select(contract => contract.GetGenericArguments()[0]);

    public static bool HasQueuedHooks(Type listenerType, Type handled) =>
        typeof(IQueuedListener<>).MakeGenericType(handled).IsAssignableFrom(listenerType);

    public static Task InvokeAsync(object listener, Type handled, object value, CancellationToken cancellationToken) =>
        InvokerFor(handled).InvokeAsync(listener, value, cancellationToken);

    public static bool ShouldQueue(object listener, Type handled, object value) =>
        InvokerFor(handled).ShouldQueue(listener, value);

    public static string? ViaConnection(object listener, Type handled, object value) =>
        InvokerFor(handled).ViaConnection(listener, value);

    public static string? ViaQueue(object listener, Type handled, object value) =>
        InvokerFor(handled).ViaQueue(listener, value);

    public static TimeSpan? Delay(object listener, Type handled, object value) =>
        InvokerFor(handled).Delay(listener, value);

    public static IReadOnlyList<TimeSpan>? Backoff(object listener, Type handled) =>
        InvokerFor(handled).Backoff(listener);

    public static DateTimeOffset? RetryUntil(object listener, Type handled, object value, DateTimeOffset now) =>
        InvokerFor(handled).RetryUntil(listener, value, now);

    public static IReadOnlyList<IJobMiddleware> Middleware(object listener, Type handled, object value) =>
        InvokerFor(handled).Middleware(listener, value);

    public static Task FailedAsync(object listener, Type handled, object value, Exception exception, CancellationToken cancellationToken) =>
        InvokerFor(handled).FailedAsync(listener, value, exception, cancellationToken);

    private static IEventInvoker InvokerFor(Type handled) =>
        Invokers.GetOrAdd(handled, static type =>
            (IEventInvoker)Activator.CreateInstance(typeof(EventInvoker<>).MakeGenericType(type))!);

    private interface IEventInvoker
    {
        Task InvokeAsync(object listener, object value, CancellationToken cancellationToken);
        bool ShouldQueue(object listener, object value);
        string? ViaConnection(object listener, object value);
        string? ViaQueue(object listener, object value);
        TimeSpan? Delay(object listener, object value);
        IReadOnlyList<TimeSpan>? Backoff(object listener);
        DateTimeOffset? RetryUntil(object listener, object value, DateTimeOffset now);
        IReadOnlyList<IJobMiddleware> Middleware(object listener, object value);
        Task FailedAsync(object listener, object value, Exception exception, CancellationToken cancellationToken);
    }

    private sealed class EventInvoker<TEvent> : IEventInvoker
        where TEvent : class
    {
        public Task InvokeAsync(object listener, object value, CancellationToken cancellationToken) =>
            ((IListener<TEvent>)listener).HandleAsync((TEvent)value, cancellationToken);

        public bool ShouldQueue(object listener, object value) =>
            ((IQueuedListener<TEvent>)listener).ShouldQueue((TEvent)value);

        public string? ViaConnection(object listener, object value) =>
            ((IQueuedListener<TEvent>)listener).ViaConnection((TEvent)value);

        public string? ViaQueue(object listener, object value) =>
            ((IQueuedListener<TEvent>)listener).ViaQueue((TEvent)value);

        public TimeSpan? Delay(object listener, object value) =>
            ((IQueuedListener<TEvent>)listener).Delay((TEvent)value);

        public IReadOnlyList<TimeSpan>? Backoff(object listener) =>
            ((IQueuedListener<TEvent>)listener).Backoff;

        public DateTimeOffset? RetryUntil(object listener, object value, DateTimeOffset now) =>
            ((IQueuedListener<TEvent>)listener).RetryUntil((TEvent)value, now);

        public IReadOnlyList<IJobMiddleware> Middleware(object listener, object value) =>
            listener is IQueuedListener<TEvent> queued
                ? queued.Middleware((TEvent)value) ?? []
                : [];

        public Task FailedAsync(object listener, object value, Exception exception, CancellationToken cancellationToken) =>
            listener is IQueuedListener<TEvent> queued
                ? queued.FailedAsync((TEvent)value, exception, cancellationToken)
                : Task.CompletedTask;
    }
}
