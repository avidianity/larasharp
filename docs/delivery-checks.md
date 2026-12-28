# Event listeners and notification delivery

## Event contracts

Listeners can subscribe to a class, base class or implemented interface.
Dispatch invokes each listener class once.
An exact match wins, then the first matching contract in ordinal full-name order.
Queued listeners store the concrete payload type separately from the subscription.
Include concrete event types in the assemblies scanned by `JobDiscovery.Discover` or explicitly register them in `JobRegistry`.
Mark an event or inline listener with `[AfterCommit]` to run it only after an ambient transaction commits, or wrap work in `EventDispatcher.DeferAsync` to buffer events until the work succeeds.
Use `EventFake.Register(services, typeof(OrderShipped))` or `.Except(...)` to fake selected events across DI scopes while letting unselected events execute their real listeners.

## Notification preferences, routing, and middleware

Override `ShouldSendAsync(recipient, channel, cancellationToken)` on a `Notification` for per-notification conditional delivery, or register a scoped `INotificationEligibility` from `Larasharp.Framework.Notifications.Contracts` for global preference checks.
The worker evaluates `ShouldSendAsync` on each attempt before rendering.
Look up the current preference by `recipient.Id` because the queued recipient is a snapshot.
Returning false skips only that channel and completes the job successfully.
Without a registration, workers deliver all requested channels.
Customize per-channel queueing declaratively on `Notification` with `ViaQueues`, `ViaConnections`, `ViaDelays`, `AfterCommit`, `MaxExceptions`, `FailOnTimeout`, and `Middleware(recipient, channel)`.
Send on-demand anonymous notifications with `notifier.Route(Notification.Mail, "guest@example.test").Route("webhook", "https://...").SendAsync(notice, token)` and inspect routes on custom channels via `recipient.RouteFor(channel)`.
Manage persisted database notifications via `INotificationStore` (`SaveAsync`, `ListAsync`, `MarkAsReadAsync`, `MarkAsUnreadAsync`, `MarkAllAsReadAsync`, and `DeleteAsync`).
Install `Larasharp.Notifications.Database` for PostgreSQL or SQLite persistence, or register a custom `INotificationStore`; delivering to `Notification.Database` without a store fails.

## Testing queued notifications

Call `QueueFake.Register(services)` to replace queue connections and batch storage in DI, and `NotificationFake.Register(services)` to replace default and named notification transports.
After requesting an invoice notification, check each queued channel separately.

```csharp
queue.AssertNotificationQueued<InvoiceReady>(buyer, Notification.Mail);
queue.AssertNotificationQueued<InvoiceReady>(buyer, Notification.Text);
queue.AssertNotificationNotQueued<InvoiceReady>(buyer, Notification.Database);
notifications.AssertNothingSent();
```

The fake driver records jobs, chains, and batches without executing them.
Use `QueueFake` assertions such as `AssertPushed`, `AssertPushedTimes`, `AssertNotPushed`, `AssertPushedOn`, `AssertPushedOnConnection`, `AssertPushedDelayed`, `AssertChained`, `AssertPushedWithChain`, `AssertPushedWithoutChain`, `AssertBatched`, `AssertBatchCount`, and `AssertNothingBatched`.
Use `notifications.SentTo<InvoiceReady>(buyer)`, `SentOf<InvoiceReady>()`, `AssertSentTo`, `AssertNotSentTo`, `AssertNotSent`, `AssertSentTimes`, `AssertSentOnDemand`, `AssertSentOnDemandTimes`, `AssertNothingSentTo`, `AssertCount`, `AssertNothingSent`, and `Reset` to check rendered deliveries after workers execute.
Both fakes match recipients by `Recipient.Id` even when contact details or time zones change.
Check `Delivery.Route` separately to verify the address used for delivery.
