using Larasharp.Framework.Mail.Contracts;

namespace Larasharp.Framework.Mail;

/// <summary>Fluent sending extensions for <see cref="IMailManager"/>.</summary>
public static class MailManagerExtensions
{
    /// <summary>Begins a fluent mail send/queue chain targeting one or more To recipients.</summary>
    public static PendingMail To(this IMailManager manager, params string[] addresses) =>
        new(manager, addresses);
}
