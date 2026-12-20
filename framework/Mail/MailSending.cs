using Larasharp.Framework.Events;

namespace Larasharp.Framework.Mail;

/// <summary>Call Cancel from an inline listener to prevent submission.</summary>
[InlineEvent]
public sealed class MailSending(Email email)
{
    public Email Email { get; } = email;
    public bool Cancelled { get; private set; }
    public void Cancel() => Cancelled = true;
}
