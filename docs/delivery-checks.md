# Event listeners and notification delivery

## Event contracts

Listeners can subscribe to a class, base class or implemented interface.
Dispatch invokes each listener class once.
An exact match wins, then the first matching contract in ordinal full-name order.
Queued listeners store the concrete payload type separately from the subscription.
Include concrete event types in the assemblies scanned by `JobDiscovery.Discover` or explicitly register them in `JobRegistry`.
Mark an event or inline listener with `[AfterCommit]` to run it only after an ambient transaction commits, or wrap work in `EventDispatcher.DeferAsync` to buffer events until the work succeeds.
Use `EventFake.Register(services, typeof(OrderShipped))` or `.Except(...)` to fake selected events across DI scopes while letting unselected events execute their real listeners.

## Notification preferences

Register a scoped `INotificationEligibility` from `Larasharp.Framework.Notifications.Contracts` to check current preferences.
The worker calls `ShouldSendAsync(recipient, notification, channel, cancellationToken)` on each attempt before rendering.
Look up the current preference by `recipient.Id` because the queued recipient is a snapshot.
Returning false skips only that channel and completes the job successfully.
Without a registration, workers deliver all requested channels.

## Testing queued notifications

Use `QueueFake` as the queue driver and `NotificationFake` as the notification transport.
After requesting an invoice notification, check each queued channel separately.

```csharp
queue.AssertNotificationQueued<InvoiceReady>(buyer, Notification.Mail);
queue.AssertNotificationQueued<InvoiceReady>(buyer, Notification.Text);
notifications.AssertNothingSent();
```

The fake driver records jobs without executing them.
Use `notifications.SentTo<InvoiceReady>(buyer)` to check rendered deliveries after workers execute.
Both fakes match recipients by `Recipient.Id` even when contact details or time zones change.
Check `Delivery.Route` separately to verify the address used for delivery.
