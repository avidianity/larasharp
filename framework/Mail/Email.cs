namespace Larasharp.Framework.Mail;

/// <summary>A plain text email ready for delivery.</summary>
public sealed record Email(string To, string Subject, string Body);
