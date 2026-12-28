using Larasharp.Framework.Support;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Mail.Contracts;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Runs the sending and sent listeners around one transport submission.</summary>
public abstract class MailTransport : IMailTransport
{
    internal IServiceScopeFactory? Scopes { get; set; }
    internal MailGlobals? Globals { get; set; }

    public async Task SendAsync(Email email, CancellationToken cancellationToken) =>
        _ = await TrySendAsync(email, cancellationToken).ConfigureAwait(false);

    /// <summary>Returns whether the transport sent the message.</summary>
    public Task<bool> TrySendAsync(Email email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        if (Globals is not null)
            email = Globals.Apply(email);
        MailValidator.Validate(email);
        cancellationToken.ThrowIfCancellationRequested();
        return MailTelemetry.DeliverAsync(GetType().Name, email, () => ExecuteSendAsync(email, cancellationToken));
    }

    private async Task<bool> ExecuteSendAsync(Email email, CancellationToken cancellationToken)
    {
        if (Scopes is null)
        {
            await DeliverAsync(email, null, cancellationToken).ConfigureAwait(false);
            return true;
        }
        if (ActiveScope.Current?.Provider is { } current)
            return await SubmitAsync(current, email, cancellationToken).ConfigureAwait(false);

        var scope = Scopes.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        return await SubmitAsync(scope.ServiceProvider, email, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> SubmitAsync(IServiceProvider services, Email email, CancellationToken token)
    {
        var events = services.GetService<IEventDispatcher>();
        if (events is not null)
        {
            var sending = new MailSending(email);
            await events.DispatchAsync(sending, token).ConfigureAwait(false);
            if (sending.Cancelled)
                return false;
        }

        await DeliverAsync(email, services, token).ConfigureAwait(false);
        if (events is not null)
            await events.DispatchAsync(new MailSent(email), token).ConfigureAwait(false);
        return true;
    }

    private protected abstract Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken);
}
