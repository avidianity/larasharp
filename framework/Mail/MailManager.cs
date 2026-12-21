using Larasharp.Framework.Configuration;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Mail;

/// <summary>Resolves named mailers and dispatches or queues standalone email and mailables.</summary>
public sealed class MailManager(IServiceProvider services, ApplicationOptions options, MailGlobals? globals = null) : IMailManager
{
    private readonly IServiceProvider services = services ?? throw new ArgumentNullException(nameof(services));
    private readonly ApplicationOptions options = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public string DefaultMailer => options.Mail.Mailer;

    /// <inheritdoc />
    public MailGlobals Globals { get; } = globals ?? new MailGlobals();

    /// <inheritdoc />
    public IMailTransport Mailer(string? name = null)
    {
        if (name is null)
            return services.GetRequiredService<IMailTransport>();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return services.GetKeyedService<IMailTransport>(name)
            ?? throw new ArgumentException($"Unknown mailer '{name}'.", nameof(name));
    }

    /// <inheritdoc />
    public Task SendAsync(Email email, CancellationToken cancellationToken) =>
        Mailer().SendAsync(Globals.Apply(email), cancellationToken);

    /// <inheritdoc />
    public Task SendAsync(IMailable mailable, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mailable);
        var target = Unwrap(mailable);
        if (MailDispatch.QueueAttributeOf(target) is not null)
            return QueueAsync(mailable, null, mailable.ViaMailer, cancellationToken);
        var email = Globals.Apply(mailable.Build());
        return Mailer(mailable.ViaMailer).SendAsync(email, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> QueueAsync(Email email, CancellationToken cancellationToken) =>
        QueueAsync(email, new DispatchOptions(), null, cancellationToken);

    /// <inheritdoc />
    public Task<bool> QueueAsync(Email email, DispatchOptions options, string? mailer, CancellationToken cancellationToken)
    {
        var resolved = Globals.Apply(email);
        MailValidator.Validate(resolved);
        ArgumentNullException.ThrowIfNull(options);
        _ = Mailer(mailer);
        var queue = RequireQueue();
        return queue.DispatchAsync(new SendEmailJob { Email = resolved, Mailer = mailer }, options, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> QueueAsync(IMailable mailable, DispatchOptions? options = null, string? mailer = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mailable);
        var target = Unwrap(mailable);
        var attribute = MailDispatch.QueueAttributeOf(target);
        var resolvedMailer = mailer ?? mailable.ViaMailer;
        var resolvedEmail = Globals.Apply(mailable.Build());
        MailValidator.Validate(resolvedEmail);
        _ = Mailer(resolvedMailer);
        var queue = RequireQueue();
        var mergedOptions = MailDispatch.MergeOptions(attribute, options);
        var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var retryUntil = mailable.RetryUntil(now);
        var job = SendEmailJob.Create(resolvedEmail, resolvedMailer, attribute, mailable.Backoff, retryUntil);
        return queue.DispatchAsync(job, mergedOptions, cancellationToken);
    }

    private QueueManager RequireQueue() =>
        services.GetService<QueueManager>()
        ?? throw new InvalidOperationException("Queueing email requires QueueManager to be registered.");

    private static IMailable Unwrap(IMailable mailable) =>
        mailable is PendingMail.WrappedMailable wrapped ? wrapped.Inner : mailable;
}
