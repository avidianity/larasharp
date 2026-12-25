namespace Larasharp.Framework.Broadcasting;

/// <summary>Represents a public broadcast channel.</summary>
public class Channel : IEquatable<Channel>
{
    private static readonly string[] ProtectedPrefixes = ["private-encrypted-", "private-", "presence-"];

    public Channel(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RequireExactPrefix(name);
        Name = name;
    }

    /// <summary>Gets the full wire channel name.</summary>
    public string Name { get; }

    /// <summary>Strips <c>private-encrypted-</c>, <c>private-</c>, or <c>presence-</c> prefixes.</summary>
    public static string NormalizeName(string channelName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        if (channelName.StartsWith("private-encrypted-", StringComparison.Ordinal))
            return channelName["private-encrypted-".Length..];
        if (channelName.StartsWith("private-", StringComparison.Ordinal))
            return channelName["private-".Length..];
        if (channelName.StartsWith("presence-", StringComparison.Ordinal))
            return channelName["presence-".Length..];
        return channelName;
    }

    /// <summary>Returns true when <paramref name="channelName"/> requires channel authorization.</summary>
    public static bool RequiresAuthorization(string channelName) =>
        IsPrivate(channelName) || IsPresence(channelName);

    /// <summary>Returns true for <c>private-*</c> or <c>private-encrypted-*</c> channel names.</summary>
    public static bool IsPrivate(string channelName)
    {
        ArgumentNullException.ThrowIfNull(channelName);
        return channelName.StartsWith("private-", StringComparison.Ordinal);
    }

    /// <summary>Returns true for <c>private-encrypted-*</c> channel names.</summary>
    public static bool IsEncryptedPrivate(string channelName)
    {
        ArgumentNullException.ThrowIfNull(channelName);
        return channelName.StartsWith("private-encrypted-", StringComparison.Ordinal);
    }

    /// <summary>Returns true for <c>presence-*</c> channel names.</summary>
    public static bool IsPresence(string channelName)
    {
        ArgumentNullException.ThrowIfNull(channelName);
        return channelName.StartsWith("presence-", StringComparison.Ordinal);
    }

    /// <summary>Refuses a name that only looks like a private, encrypted or presence channel, because its events would be public.</summary>
    internal static void RequireExactPrefix(string channelName)
    {
        ArgumentNullException.ThrowIfNull(channelName);
        var trimmed = channelName.Trim();
        var prefix = ProtectedPrefixes.FirstOrDefault(candidate => trimmed.StartsWith(candidate, StringComparison.OrdinalIgnoreCase));
        if (prefix is not null && (trimmed.Length != channelName.Length || !channelName.StartsWith(prefix, StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                $"Channel '{channelName}' is not a valid '{prefix}' channel. Write the prefix in lowercase, without spaces around the name.", nameof(channelName));
        }
    }

    protected static string ValidateBaseName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return name;
    }

    public bool Equals(Channel? other) =>
        other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is Channel other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);

    public override string ToString() => Name;
}
