namespace Larasharp.Framework.Mail;

/// <summary>An email message ready for delivery or queueing.</summary>
public sealed record Email(string To, string Subject, string Body) : EmailContent(Subject, Body)
{
    /// <inheritdoc />
    public bool Equals(Email? other) =>
        other is not null && string.Equals(To, other.To, StringComparison.Ordinal) && base.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(base.GetHashCode(), StringComparer.Ordinal.GetHashCode(To));
}
