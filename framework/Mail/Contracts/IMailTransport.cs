namespace Larasharp.Framework.Mail.Contracts;

/// <summary>Delivers email independently of the notification system.</summary>
public interface IMailTransport
{
    Task SendAsync(Email email, CancellationToken cancellationToken);
}
