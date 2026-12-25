# Mail

Select the default transport with `MAIL_MAILER`.
Inject `IMailTransport` or use the scoped mail service.
Both direct mail and queued mail notifications use the selected transport.

```csharp
await mail.SendAsync(new Email("reader@example.test", "Welcome", "Hello"), cancellationToken);
```

Messages require a bare recipient address, a non-empty single-line subject and a plain text body.
Set optional `AdditionalTo`, `HtmlBody`, `From`, `FromName`, `ReplyTo`, `Cc`, `Bcc`, `Attachments` (including inline `ContentId` resources via `FromBytes`, `FromText`, `FromFile`, `FromStream`, and `Inline`), `Headers`, `Tags`, and `Metadata` on `Email`.
All built-in transports validate addresses, display names, headers, tags, metadata, and attachments before submission.
Configure global defaults and staging redirection via `MAIL_FROM_NAME`, `MAIL_ALWAYS_TO`, and `MAIL_ALWAYS_REPLY_TO`, or programmatically via `IMailManager.Globals` (`AlwaysFrom`, `AlwaysReplyTo`, `AlwaysTo`).
When `AlwaysTo` is active, outgoing messages redirect to the global address and strip `AdditionalTo`, `Cc`, and `Bcc`.
The `log` default records an informational `mail.logged` event through the configured log channel.
It omits the recipient, subject and body.
Use `array` to capture complete messages in memory for tests, and call `Clear()` to reset captured messages.
Neither mailer delivers email externally.

The record `MailSettings` holds these settings, and `config/MailConfig.cs` [changes them in code](configuration.md#settings-of-a-package).
A wrong setting stops the start with a sentence such as `MAIL_PORT must be between 1 and 65535.`

## SMTP

```dotenv
MAIL_MAILER=smtp
MAIL_FROM_ADDRESS=sender@example.test
MAIL_HOST=smtp.example.test
MAIL_PORT=587
MAIL_STARTTLS=true
```

Supply `MAIL_USERNAME` and `MAIL_PASSWORD` together when the server requires authentication.
The default port is 587 and the client requires STARTTLS by default.
Implicit TLS on port 465 is unsupported, and the transport rejects port 465 when it is created instead of hanging until the timeout.
Only local and testing environments may disable STARTTLS for an unauthenticated test server.

## SendGrid

Set `MAIL_MAILER=sendgrid`, configure `MAIL_FROM_ADDRESS` with a verified sender and store a private key in `SENDGRID_API_KEY`.
The transport submits one request to the global SendGrid v3 Mail Send endpoint.
HTTP 202 means SendGrid accepted the request.
It does not confirm inbox delivery.
The transport does not retry or follow redirects.
Consider possible duplicate delivery before retrying an uncertain result.

## Named, failover, and round-robin transports

Import `Larasharp.Framework.Mail.Contracts` for the interfaces and `Larasharp.Framework.Mail.Transports` for the implementations.

Resolve a configured transport explicitly with `IMailManager.Mailer("smtp")` or `services.GetRequiredKeyedService<IMailTransport>("smtp")`.
Configure `MAIL_MAILER=failover` with `MAIL_FAILOVER_MAILERS=smtp,sendgrid` to fall back across transports in order when one fails.
Configure `MAIL_MAILER=roundrobin` with `MAIL_ROUNDROBIN_MAILERS=smtp,sendgrid` to distribute sends evenly with automatic fallback.
Use fluent `IMailManager.To(...)` (`Cc`, `Bcc`, `ReplyTo`, `From`, `Via`, `SendAsync`, `QueueAsync`, `LaterAsync`) or subclass `Mailable` (implementing `IMailable`) and decorate with `[ShouldQueue]` so `SendAsync(mailable, token)` automatically queues via `SendEmailJob` with retry, backoff, timeout, and deadline options.
Supply the corresponding settings even when another mailer is the default.
Register custom transports with `services.AddKeyedSingleton<IMailTransport, ExampleTransport>("example")`.
Use `MailFake` to intercept direct mail, queued mail, and mail notifications in tests.
Selecting the array notification transport alone does not prevent external mail delivery.

## Testing named and queued mailers

Call `var fake = MailFake.Register(services);` after registering all transports and before building the service provider.
This replaces `IMailManager`, the default mailer, and every registered named mailer, including custom transports.
Inspect `fake.Sent`, `fake.SentVia("smtp")`, `fake.Queued`, and `fake.QueuedVia("smtp")`.
Use `AssertSent`, `AssertNotSent`, `AssertSentVia`, `AssertSentTo`, `AssertNotSentTo`, `AssertSentTimes`, `AssertSentCount`, `AssertNothingSent`, `AssertQueued`, `AssertNotQueued`, `AssertQueuedVia`, `AssertQueuedTo`, `AssertQueuedTimes`, `AssertQueuedCount`, `AssertNothingQueued`, `AssertOutgoingCount`, `AssertNothingOutgoing`, and `Reset`.
Registering only an unkeyed `IMailTransport` leaves named mailers live.

## Submission events

The built-in mailers registered by the provider dispatch `MailSending` before submission.
An inline `IListener<MailSending>` can inspect `value.Email` and call `value.Cancel()` to skip submission.
Only a successful submission raises `MailSent`.
These events contain private message data and cannot use queued listeners.
A listener exception propagates to the caller, including after submission.
Avoid retrying accepted mail if a `MailSent` listener fails.
The mail fake captures messages without running transport listeners.

See [notification delivery checks](delivery-checks.md) for worker eligibility and queued assertions.
