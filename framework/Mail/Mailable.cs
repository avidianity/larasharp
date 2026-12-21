using Larasharp.Framework.Mail.Contracts;

namespace Larasharp.Framework.Mail;

/// <summary>Base class for reusable mailables. Decorate subclasses with <c>[ShouldQueue]</c> for automatic queueing.</summary>
public abstract class Mailable : IMailable
{
    /// <inheritdoc />
    public virtual string? ViaMailer => null;

    /// <inheritdoc />
    public virtual IReadOnlyList<TimeSpan>? Backoff => null;

    /// <inheritdoc />
    public virtual DateTimeOffset? RetryUntil(DateTimeOffset now) => null;

    /// <inheritdoc />
    public abstract Email Build(string? defaultTo = null);
}
