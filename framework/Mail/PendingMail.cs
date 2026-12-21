using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Mail;

/// <summary>Fluent builder returned by <see cref="IMailManager.To"/> mirroring Laravel's <c>PendingMail</c>.</summary>
public sealed class PendingMail
{
    private readonly IMailManager manager;
    private readonly List<string> to = [];
    private readonly List<string> cc = [];
    private readonly List<string> bcc = [];
    private string? replyTo;
    private string? from;
    private string? fromName;
    private string? mailer;

    internal PendingMail(IMailManager manager, string[] addresses)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        To(addresses);
    }

    /// <summary>Adds one or more primary To recipients.</summary>
    public PendingMail To(params string[] addresses)
    {
        AddAddresses(to, addresses, nameof(addresses));
        return this;
    }

    /// <summary>Adds one or more CC recipients.</summary>
    public PendingMail Cc(params string[] addresses)
    {
        AddAddresses(cc, addresses, nameof(addresses));
        return this;
    }

    /// <summary>Adds one or more BCC recipients.</summary>
    public PendingMail Bcc(params string[] addresses)
    {
        AddAddresses(bcc, addresses, nameof(addresses));
        return this;
    }

    /// <summary>Sets the Reply-To address.</summary>
    public PendingMail ReplyTo(string address)
    {
        _ = MailValidator.ValidateAddress(address, nameof(address));
        replyTo = address;
        return this;
    }

    /// <summary>Sets the From address and optional display name.</summary>
    public PendingMail From(string address, string? name = null)
    {
        _ = MailValidator.ValidateAddress(address, nameof(address));
        if (name is not null)
            MailValidator.ValidateSingleLine(name, nameof(name));
        from = address;
        fromName = name;
        return this;
    }

    /// <summary>Selects a specific named mailer for delivery.</summary>
    public PendingMail Via(string mailerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mailerName);
        mailer = mailerName;
        return this;
    }

    /// <summary>Sends <paramref name="email"/> immediately (using the selected named mailer if set).</summary>
    public Task SendAsync(Email email, CancellationToken cancellationToken = default)
    {
        var merged = ApplyTo(email);
        return mailer is null
            ? manager.SendAsync(merged, cancellationToken)
            : manager.Mailer(mailer).SendAsync(manager.Globals.Apply(merged), cancellationToken);
    }

    /// <summary>Sends <paramref name="mailable"/> immediately, or queues it automatically when decorated with <c>[ShouldQueue]</c>.</summary>
    public Task SendAsync(IMailable mailable, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mailable);
        return manager.SendAsync(new WrappedMailable(mailable, this, mailer), cancellationToken);
    }

    /// <summary>Queues <paramref name="email"/> for background delivery.</summary>
    public Task<bool> QueueAsync(Email email, DispatchOptions? options = null, CancellationToken cancellationToken = default) =>
        manager.QueueAsync(ApplyTo(email), options ?? new DispatchOptions(), mailer, cancellationToken);

    /// <summary>Queues <paramref name="mailable"/> for background delivery.</summary>
    public Task<bool> QueueAsync(IMailable mailable, DispatchOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mailable);
        return manager.QueueAsync(new WrappedMailable(mailable, this, mailer), options, mailer ?? mailable.ViaMailer, cancellationToken);
    }

    /// <summary>Queues <paramref name="email"/> for delayed background delivery.</summary>
    public Task<bool> LaterAsync(TimeSpan delay, Email email, CancellationToken cancellationToken = default) =>
        manager.LaterAsync(delay, ApplyTo(email), mailer, cancellationToken);

    /// <summary>Queues <paramref name="mailable"/> for delayed background delivery.</summary>
    public Task<bool> LaterAsync(TimeSpan delay, IMailable mailable, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mailable);
        return manager.LaterAsync(delay, new WrappedMailable(mailable, this, mailer), mailer ?? mailable.ViaMailer, cancellationToken);
    }

    private Email ApplyTo(Email email)
    {
        ArgumentNullException.ThrowIfNull(email);
        var primaryTo = to.Count > 0 ? to[0] : email.To;
        var extraTo = BuildExtraTo(primaryTo, email);
        return email with
        {
            To = primaryTo,
            AdditionalTo = extraTo,
            Cc = cc.Count == 0 ? email.Cc : [.. email.Cc, .. cc],
            Bcc = bcc.Count == 0 ? email.Bcc : [.. email.Bcc, .. bcc],
            ReplyTo = replyTo ?? email.ReplyTo,
            From = from ?? email.From,
            FromName = fromName ?? email.FromName,
        };
    }

    private IReadOnlyList<string> BuildExtraTo(string primaryTo, Email email)
    {
        if (to.Count <= 1 && string.Equals(primaryTo, email.To, StringComparison.OrdinalIgnoreCase))
            return email.AdditionalTo;
        var merged = new List<string>();
        for (var i = 1; i < to.Count; i++)
            merged.Add(to[i]);
        if (!string.Equals(email.To, primaryTo, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(email.To))
            merged.Add(email.To);
        merged.AddRange(email.AdditionalTo);
        return merged;
    }

    private static void AddAddresses(List<string> target, string[] addresses, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(addresses, parameterName);
        if (addresses.Length == 0)
            throw new ArgumentException("At least one email address is required.", parameterName);
        foreach (var address in addresses)
        {
            _ = MailValidator.ValidateAddress(address, parameterName);
            target.Add(address);
        }
    }

    internal sealed class WrappedMailable(IMailable inner, PendingMail pending, string? mailer) : IMailable
    {
        public IMailable Inner { get; } = inner;

        public string? ViaMailer => mailer ?? Inner.ViaMailer;

        public IReadOnlyList<TimeSpan>? Backoff => Inner.Backoff;

        public DateTimeOffset? RetryUntil(DateTimeOffset now) => Inner.RetryUntil(now);

        public Email Build(string? defaultTo = null) =>
            pending.ApplyTo(Inner.Build(pending.to.Count > 0 ? pending.to[0] : defaultTo));
    }
}
