using Larasharp.Framework.Mail;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Testing;

/// <summary>A queued email captured by <see cref="MailFake"/> with its target mailer and queue dispatch options.</summary>
public sealed record QueuedEmail(Email Email, string? Mailer, DispatchOptions Options);
