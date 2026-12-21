# Mail

Select the default transport with `MAIL_MAILER`.
Inject `IMailTransport` or use the scoped mail service.
Both direct mail and queued mail notifications use the selected transport.

```csharp
await mail.SendAsync(new Email("reader@example.test", "Welcome", "Hello"), cancellationToken);
```

Messages require a bare recipient address, a non-empty single-line subject and a plain text body.
Set optional `HtmlBody`, `From`, `ReplyTo`, `Cc`, `Bcc`, `Attachments` and `Headers` on `Email` for multipart HTML, extra recipients, Base64-encoded attachments and custom MIME headers.
All built-in transports validate addresses, headers and attachments before submission.
The `log` default records an informational `mail.logged` event through the configured log channel.
It omits the recipient, subject and body.
Use `array` to capture complete messages in memory for tests.
Neither mailer delivers email externally.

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
Implicit TLS on port 465 is unsupported.
Only local and testing environments may disable STARTTLS for an unauthenticated test server.

## SendGrid

Set `MAIL_MAILER=sendgrid`, configure `MAIL_FROM_ADDRESS` with a verified sender and store a private key in `SENDGRID_API_KEY`.
The transport submits one request to the global SendGrid v3 Mail Send endpoint.
HTTP 202 means SendGrid accepted the request.
It does not confirm inbox delivery.
The transport does not retry or follow redirects.
Consider possible duplicate delivery before retrying an uncertain result.

## Named transports

Import `Larasharp.Framework.Mail.Contracts` for the interface and `Larasharp.Framework.Mail.Transports` for the implementations.

Resolve a configured transport explicitly with `IMailManager.Mailer("smtp")` or `services.GetRequiredKeyedService<IMailTransport>("smtp")`.
Use `IMailManager.QueueAsync(email, cancellationToken)` or `QueueAsync(email, options, mailer, cancellationToken)` to queue standalone email through `SendEmailJob`.
Supply the corresponding settings even when another mailer is the default.
Register custom transports with `services.AddKeyedSingleton<IMailTransport, ExampleTransport>("example")`.
Use `MailFake` to intercept both direct mail and mail notifications in tests.
Selecting the array notification transport alone does not prevent external mail delivery.

## Testing named mailers

Call `var fake = MailFake.Register(services);` after registering all transports and before building the service provider.
This replaces the default mailer and every registered named mailer, including custom transports.
Inspect `fake.Sent` for all messages, `fake.SentVia("smtp")` for explicit sends through the named transport, or use `AssertSent`, `AssertNotSent`, `AssertSentVia`, `AssertSentTo`, `AssertNotSentTo`, `AssertSentTimes`, and `AssertNothingSent`.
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
