using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Mail;

/// <summary>Delivers a queued standalone <see cref="Email"/> through the default or named mailer.</summary>
public sealed class SendEmailJob : Job
{
    /// <summary>Gets the email message to send.</summary>
    public required Email Email { get; init; }

    /// <summary>Gets the optional named mailer, or null for the default mailer.</summary>
    public string? Mailer { get; init; }

    /// <inheritdoc />
    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var transport = ResolveTransport(context.Services);
        return transport.SendAsync(Email, cancellationToken);
    }

    private IMailTransport ResolveTransport(IServiceProvider? services)
    {
        if (services?.GetService<IMailManager>() is { } manager)
            return manager.Mailer(Mailer);
        if (Mailer is not null)
            return services?.GetKeyedService<IMailTransport>(Mailer)
                ?? throw new ArgumentException($"Unknown mailer '{Mailer}'.");
        return services?.GetService<IMailTransport>()
            ?? throw new InvalidOperationException("Sending queued email requires IMailTransport to be registered.");
    }
}
