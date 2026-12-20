# Mail

Select the default transport with `MAIL_MAILER`.
Inject `IMailTransport` or use the scoped mail service.
Both direct mail and queued mail notifications use the selected transport.

```csharp
await mail.SendAsync(new Email("reader@example.test", "Welcome", "Hello"), cancellationToken);
```

Messages contain one recipient, a subject and a plain text body.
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

Resolve a configured transport explicitly with `services.GetRequiredKeyedService<IMailTransport>("smtp")`.
Supply the corresponding settings even when another mailer is the default.
Register custom transports with `services.AddKeyedSingleton<IMailTransport, ExampleTransport>("example")`.
Use `MailFake` to intercept both direct mail and mail notifications in tests.
Selecting the array notification transport alone does not prevent external mail delivery.
