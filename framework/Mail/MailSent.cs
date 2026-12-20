using Larasharp.Framework.Events;

namespace Larasharp.Framework.Mail;

/// <summary>Raised after the transport accepts the message.</summary>
[InlineEvent]
public sealed record MailSent(Email Email);
