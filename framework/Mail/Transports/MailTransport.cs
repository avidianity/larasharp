using Larasharp.Framework.Support;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Mail.Contracts;

namespace Larasharp.Framework.Mail.Transports;

/// <summary>Runs the sending and sent listeners around one transport submission.</summary>
public abstract class MailTransport : IMailTransport
{
    internal IServiceScopeFactory? Scopes { get; init; }

    public async Task SendAsync(Email email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        cancellationToken.ThrowIfCancellationRequested();
        if (Scopes is null)
        {
            await DeliverAsync(email, null, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (ActiveScope.Current.Value?.Provider is { } current)
        {
            await SubmitAsync(current, email, cancellationToken).ConfigureAwait(false);
            return;
        }

        var scope = Scopes.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var services = scope.ServiceProvider;
        await SubmitAsync(services, email, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task SubmitAsync(IServiceProvider services, Email email, CancellationToken token)
    {
        var events = services.GetService<IEventDispatcher>();
        if (events is not null)
        {
            var sending = new MailSending(email);
            await events.DispatchAsync(sending, token).ConfigureAwait(false);
            if (sending.Cancelled)
                return;
        }

        await DeliverAsync(email, services, token).ConfigureAwait(false);
        if (events is not null)
            await events.DispatchAsync(new MailSent(email), token).ConfigureAwait(false);
    }

    private protected abstract Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken);
}
