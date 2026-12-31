using System.Collections.Concurrent;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Testing;

/// <summary>Captures sent and queued email in tests, implementing both <see cref="IMailTransport"/> and <see cref="IMailManager"/>.</summary>
public sealed class MailFake : IMailTransport, IMailManager
{
    private readonly ConcurrentQueue<(object? Mailer, Email Email)> sent = new();
    private readonly ConcurrentQueue<QueuedEmail> queued = new();
    private readonly HashSet<string>? knownMailers;
    private MailGlobals globals = new();
    private string defaultMailer = "fake";

    public MailFake()
    {
    }

    private MailFake(HashSet<string> knownMailers) => this.knownMailers = knownMailers;

    /// <inheritdoc />
    public string DefaultMailer => defaultMailer;

    /// <inheritdoc />
    public MailGlobals Globals => globals;

    /// <summary>Gets all captured sent emails in order.</summary>
    public IReadOnlyList<Email> Sent => [.. sent.Select(item => item.Email)];

    /// <summary>Gets all captured queued email records in order.</summary>
    public IReadOnlyList<QueuedEmail> Queued => [.. queued];

    /// <summary>Replaces every registered default/named <see cref="IMailTransport"/> and <see cref="IMailManager"/>.</summary>
    public static MailFake Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var existingTransports = services.Where(item => item.ServiceType == typeof(IMailTransport)).ToArray();
        var keys = existingTransports
            .Where(item => item.IsKeyedService && item.ServiceKey is string)
            .Select(item => (string)item.ServiceKey!)
            .ToHashSet(StringComparer.Ordinal);
        var fake = new MailFake(keys);
        foreach (var item in existingTransports)
            services.Remove(item);
        foreach (var key in existingTransports.Where(item => item.IsKeyedService).Select(item => item.ServiceKey).Distinct())
        {
            services.AddKeyedSingleton<IMailTransport>(key, (provider, name) =>
                new Named(fake.Bind(provider.GetService<MailSettings>(), provider.GetService<MailGlobals>()), name));
        }
        services.AddSingleton<IMailTransport>(provider =>
            fake.Bind(provider.GetService<MailSettings>(), provider.GetService<MailGlobals>()));
        var managers = services.Where(item => item.ServiceType == typeof(IMailManager)).ToArray();
        foreach (var item in managers)
            services.Remove(item);
        services.AddSingleton<IMailManager>(provider =>
            fake.Bind(provider.GetService<MailSettings>(), provider.GetService<MailGlobals>()));
        return fake;
    }

    /// <inheritdoc />
    public IMailTransport Mailer(string? name = null)
    {
        if (name is null)
            return this;
        ValidateMailerName(name);
        return new Named(this, name);
    }

    /// <summary>Lists emails explicitly sent through the named mailer.</summary>
    public IReadOnlyList<Email> SentVia(string mailer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mailer);
        return [.. sent.Where(item => Equals(item.Mailer, mailer)).Select(item => item.Email)];
    }

    /// <summary>Lists emails explicitly queued for the named mailer.</summary>
    public IReadOnlyList<Email> QueuedVia(string mailer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mailer);
        return [.. queued.Where(item => string.Equals(item.Mailer, mailer, StringComparison.Ordinal)).Select(item => item.Email)];
    }

    /// <inheritdoc />
    public Task SendAsync(Email email, CancellationToken cancellationToken) =>
        RecordSentAsync(null, email, cancellationToken);

    /// <inheritdoc />
    public Task SendAsync(IMailable mailable, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mailable);
        var target = Unwrap(mailable);
        if (MailDispatch.QueueAttributeOf(target) is not null)
            return QueueAsync(mailable, null, mailable.ViaMailer, cancellationToken);
        if (mailable.ViaMailer is not null)
            ValidateMailerName(mailable.ViaMailer);
        return RecordSentAsync(mailable.ViaMailer, mailable.Build(), cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> QueueAsync(Email email, CancellationToken cancellationToken) =>
        QueueAsync(email, new DispatchOptions(), null, cancellationToken);

    /// <inheritdoc />
    public Task<bool> QueueAsync(Email email, DispatchOptions options, string? mailer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (mailer is not null)
            ValidateMailerName(mailer);
        var resolved = globals.Apply(email);
        MailValidator.Validate(resolved);
        cancellationToken.ThrowIfCancellationRequested();
        queued.Enqueue(new QueuedEmail(resolved, mailer, options));
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<bool> QueueAsync(IMailable mailable, DispatchOptions? options = null, string? mailer = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mailable);
        var target = Unwrap(mailable);
        var mergedOptions = MailDispatch.MergeOptions(MailDispatch.QueueAttributeOf(target), options);
        return QueueAsync(mailable.Build(), mergedOptions, mailer ?? mailable.ViaMailer, cancellationToken);
    }

    /// <summary>Clears all captured sent and queued messages.</summary>
    public void Reset()
    {
        sent.Clear();
        queued.Clear();
    }

    /// <summary>Throws unless a matching email was sent.</summary>
    public void AssertSent(Func<Email, bool>? filter = null) =>
        AssertAnyMatch(Sent, filter, expected: true, "Expected mail to be sent.");

    /// <summary>Throws if a matching email was sent.</summary>
    public void AssertNotSent(Func<Email, bool>? filter = null) =>
        AssertAnyMatch(Sent, filter, expected: false, "Unexpected mail was sent.");

    /// <summary>Throws unless a matching email was sent via the named mailer.</summary>
    public void AssertSentVia(string mailer, Func<Email, bool>? filter = null) =>
        AssertAnyMatch(SentVia(mailer), filter, expected: true, $"Expected mail via '{mailer}'.");

    /// <summary>Throws unless a matching email was sent to the address (To, AdditionalTo, Cc, or Bcc).</summary>
    public void AssertSentTo(string address, Func<Email, bool>? filter = null) =>
        AssertRecipientMatch(Sent, address, filter, expected: true, $"Expected mail for {address}.");

    /// <summary>Throws if a matching email was sent to the address (To, AdditionalTo, Cc, or Bcc).</summary>
    public void AssertNotSentTo(string address, Func<Email, bool>? filter = null) =>
        AssertRecipientMatch(Sent, address, filter, expected: false, $"Unexpected mail for {address}.");

    /// <summary>Throws unless matching emails were sent the exact number of times.</summary>
    public void AssertSentTimes(int times, Func<Email, bool>? filter = null) =>
        AssertMatchCount(Sent, times, filter, "mail");

    /// <summary>Throws unless the exact total number of emails were sent.</summary>
    public void AssertSentCount(int count) => AssertSentTimes(count);

    /// <summary>Throws if any email was sent.</summary>
    public void AssertNothingSent() =>
        FakeCheck.That(Sent.Count == 0, "Expected no mail.");

    /// <summary>Throws unless a matching email was queued.</summary>
    public void AssertQueued(Func<Email, bool>? filter = null) =>
        AssertAnyMatch(Queued.Select(item => item.Email), filter, expected: true, "Expected mail to be queued.");

    /// <summary>Throws if a matching email was queued.</summary>
    public void AssertNotQueued(Func<Email, bool>? filter = null) =>
        AssertAnyMatch(Queued.Select(item => item.Email), filter, expected: false, "Unexpected mail was queued.");

    /// <summary>Throws unless a matching email was queued for the named mailer.</summary>
    public void AssertQueuedVia(string mailer, Func<Email, bool>? filter = null) =>
        AssertAnyMatch(QueuedVia(mailer), filter, expected: true, $"Expected queued mail via '{mailer}'.");

    /// <summary>Throws unless a matching email was queued for the address (To, AdditionalTo, Cc, or Bcc).</summary>
    public void AssertQueuedTo(string address, Func<Email, bool>? filter = null) =>
        AssertRecipientMatch(Queued.Select(item => item.Email), address, filter, expected: true, $"Expected queued mail for {address}.");

    /// <summary>Throws unless matching emails were queued the exact number of times.</summary>
    public void AssertQueuedTimes(int times, Func<Email, bool>? filter = null) =>
        AssertMatchCount(Queued.Select(item => item.Email), times, filter, "queued mail");

    /// <summary>Throws unless the exact total number of emails were queued.</summary>
    public void AssertQueuedCount(int count) => AssertQueuedTimes(count);

    /// <summary>Throws if any email was queued.</summary>
    public void AssertNothingQueued() =>
        FakeCheck.That(Queued.Count == 0, "Expected no queued mail.");

    /// <summary>Throws unless the combined count of sent and queued emails equals <paramref name="count"/>.</summary>
    public void AssertOutgoingCount(int count)
    {
        var total = sent.Count + queued.Count;
        FakeCheck.That(total == count, $"Expected {count} outgoing mail message(s), found {total}.");
    }

    /// <summary>Throws if any email was sent or queued.</summary>
    public void AssertNothingOutgoing() =>
        FakeCheck.That(sent.IsEmpty && queued.IsEmpty, "Expected no outgoing mail.");

    private static void AssertAnyMatch(IEnumerable<Email> messages, Func<Email, bool>? filter, bool expected, string failure) =>
        FakeCheck.That(messages.Any(email => filter is null || filter(email)) == expected, failure);

    private static void AssertRecipientMatch(
        IEnumerable<Email> messages, string address, Func<Email, bool>? filter, bool expected, string failure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        var matched = messages.Any(email => HasRecipient(email, address) && (filter is null || filter(email)));
        FakeCheck.That(matched == expected, failure);
    }

    private static void AssertMatchCount(IEnumerable<Email> messages, int times, Func<Email, bool>? filter, string label)
    {
        var count = messages.Count(email => filter is null || filter(email));
        FakeCheck.That(count == times, $"Expected {times} {label} message(s), found {count}.");
    }

    private MailFake Bind(MailSettings? settings, MailGlobals? registeredGlobals)
    {
        if (settings is not null)
            defaultMailer = settings.Mailer;
        if (registeredGlobals is not null)
            globals = registeredGlobals;
        return this;
    }

    private void ValidateMailerName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (knownMailers is not null && !knownMailers.Contains(name))
            throw new ArgumentException($"Unknown mailer '{name}'.", nameof(name));
    }

    private Task RecordSentAsync(object? mailer, Email email, CancellationToken cancellationToken)
    {
        var resolved = globals.Apply(email);
        MailValidator.Validate(resolved);
        cancellationToken.ThrowIfCancellationRequested();
        sent.Enqueue((mailer, resolved));
        return Task.CompletedTask;
    }

    private static IMailable Unwrap(IMailable mailable) =>
        mailable is PendingMail.WrappedMailable wrapped ? wrapped.Inner : mailable;

    private static bool HasRecipient(Email email, string address) =>
        email.AllTo.Any(item => string.Equals(item, address, StringComparison.OrdinalIgnoreCase))
        || email.Cc.Any(item => string.Equals(item, address, StringComparison.OrdinalIgnoreCase))
        || email.Bcc.Any(item => string.Equals(item, address, StringComparison.OrdinalIgnoreCase));

    private sealed class Named(MailFake fake, object? mailer) : IMailTransport
    {
        public Task SendAsync(Email email, CancellationToken cancellationToken) =>
            fake.RecordSentAsync(mailer, email, cancellationToken);
    }
}
