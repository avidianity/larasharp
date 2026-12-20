namespace Larasharp.Framework.Notifications.Messages;

/// <summary>A rendered email.</summary>
/// <param name="Subject">The subject.</param>
/// <param name="Body">The plain text body.</param>
public sealed record MailMessage(string Subject, string Body);
