namespace Larasharp.Framework.Mail.Contracts;

/// <summary>Represents a reusable email definition analogous to a Laravel Mailable. Decorate with <c>[ShouldQueue]</c> to auto-queue.</summary>
public interface IMailable
{
    /// <summary>Builds the concrete <see cref="Email"/> message using an optional recipient provided by a fluent builder.</summary>
    Email Build(string? defaultTo = null);

    /// <summary>Gets an optional named mailer to use when sending or queueing this mailable.</summary>
    string? ViaMailer => null;

    /// <summary>Gets optional retry backoff delays when queued.</summary>
    IReadOnlyList<TimeSpan>? Backoff => null;

    /// <summary>Gets an optional UTC retry deadline when queued.</summary>
    DateTimeOffset? RetryUntil(DateTimeOffset now) => null;
}
