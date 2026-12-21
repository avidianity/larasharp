using System.Collections.Frozen;

namespace Larasharp.Framework.Mail;

/// <summary>Shared email content fields inherited by <see cref="Email"/> and notification mail messages.</summary>
public abstract record EmailContent(string Subject, string Body)
{
    private static readonly IReadOnlyDictionary<string, string> EmptyHeaders = FrozenDictionary<string, string>.Empty;

    /// <summary>Gets an optional HTML body sent alongside the plain text body.</summary>
    public string? HtmlBody { get; init; }

    /// <summary>Gets an optional sender address overriding the transport's default sender.</summary>
    public string? From { get; init; }

    /// <summary>Gets an optional sender display name overriding the transport's default sender name.</summary>
    public string? FromName { get; init; }

    /// <summary>Gets an optional Reply-To address.</summary>
    public string? ReplyTo { get; init; }

    /// <summary>Gets optional CC recipient addresses.</summary>
    public IReadOnlyList<string> Cc { get; init; } = [];

    /// <summary>Gets optional BCC recipient addresses.</summary>
    public IReadOnlyList<string> Bcc { get; init; } = [];

    /// <summary>Gets optional file attachments.</summary>
    public IReadOnlyList<EmailAttachment> Attachments { get; init; } = [];

    /// <summary>Gets optional custom MIME headers.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = EmptyHeaders;

    /// <summary>Gets optional provider tags/categories for analytics and campaign grouping.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Gets optional provider metadata key-value pairs.</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = EmptyHeaders;

    /// <inheritdoc />
    public virtual bool Equals(EmailContent? other) =>
        other is not null && EqualityContract == other.EqualityContract && ScalarFieldsEqual(other) && CollectionsEqual(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(EqualityContract);
        hash.Add(Subject, StringComparer.Ordinal);
        hash.Add(Body, StringComparer.Ordinal);
        hash.Add(HtmlBody, StringComparer.Ordinal);
        hash.Add(From, StringComparer.Ordinal);
        hash.Add(FromName, StringComparer.Ordinal);
        hash.Add(ReplyTo, StringComparer.Ordinal);
        hash.Add(Cc.Count);
        hash.Add(Bcc.Count);
        hash.Add(Attachments.Count);
        hash.Add(Headers.Count);
        hash.Add(Tags.Count);
        hash.Add(Metadata.Count);
        return hash.ToHashCode();
    }

    private bool ScalarFieldsEqual(EmailContent other) =>
        string.Equals(Subject, other.Subject, StringComparison.Ordinal)
        && string.Equals(Body, other.Body, StringComparison.Ordinal)
        && string.Equals(HtmlBody, other.HtmlBody, StringComparison.Ordinal)
        && string.Equals(From, other.From, StringComparison.Ordinal)
        && string.Equals(FromName, other.FromName, StringComparison.Ordinal)
        && string.Equals(ReplyTo, other.ReplyTo, StringComparison.Ordinal);

    private bool CollectionsEqual(EmailContent other) =>
        Cc.SequenceEqual(other.Cc, StringComparer.Ordinal)
        && Bcc.SequenceEqual(other.Bcc, StringComparer.Ordinal)
        && Attachments.SequenceEqual(other.Attachments)
        && Tags.SequenceEqual(other.Tags, StringComparer.Ordinal)
        && DictionaryEqual(Headers, other.Headers)
        && DictionaryEqual(Metadata, other.Metadata);

    private static bool DictionaryEqual(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right) =>
        left.Count == right.Count
        && left.All(pair => right.TryGetValue(pair.Key, out var value) && string.Equals(pair.Value, value, StringComparison.Ordinal));
}
