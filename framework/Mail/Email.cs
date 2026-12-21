namespace Larasharp.Framework.Mail;

/// <summary>An email message ready for delivery or queueing.</summary>
public sealed record Email(string To, string Subject, string Body) : EmailContent(Subject, Body)
{
    /// <summary>Gets optional additional primary To recipient addresses.</summary>
    public IReadOnlyList<string> AdditionalTo { get; init; } = [];

    /// <summary>Gets all primary To recipient addresses in order.</summary>
    public IReadOnlyList<string> AllTo => AdditionalTo.Count == 0 ? [To] : [To, .. AdditionalTo];

    /// <inheritdoc />
    public bool Equals(Email? other) =>
        other is not null
        && string.Equals(To, other.To, StringComparison.Ordinal)
        && AdditionalTo.SequenceEqual(other.AdditionalTo, StringComparer.Ordinal)
        && base.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(base.GetHashCode(), StringComparer.Ordinal.GetHashCode(To), AdditionalTo.Count);
}
