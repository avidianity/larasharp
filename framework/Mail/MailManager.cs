using Larasharp.Framework.Configuration;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Mail;

/// <summary>Resolves named mailers and dispatches or queues standalone email.</summary>
public sealed class MailManager(IServiceProvider services, ApplicationOptions options) : IMailManager
{
    private readonly IServiceProvider services = services ?? throw new ArgumentNullException(nameof(services));
    private readonly ApplicationOptions options = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public string DefaultMailer => options.Mail.Mailer;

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
        Mailer().SendAsync(email, cancellationToken);

    /// <inheritdoc />
    public Task<bool> QueueAsync(Email email, CancellationToken cancellationToken) =>
        QueueAsync(email, new DispatchOptions(), null, cancellationToken);

    /// <inheritdoc />
    public Task<bool> QueueAsync(Email email, DispatchOptions options, string? mailer, CancellationToken cancellationToken)
    {
        MailValidator.Validate(email);
        ArgumentNullException.ThrowIfNull(options);
        _ = Mailer(mailer);
        var queue = services.GetService<QueueManager>()
            ?? throw new InvalidOperationException("Queueing email requires QueueManager to be registered.");
        return queue.DispatchAsync(new SendEmailJob { Email = email, Mailer = mailer }, options, cancellationToken);
    }
}
