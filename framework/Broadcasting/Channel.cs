using System.Text;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Represents a public broadcast channel.</summary>
public class Channel : IEquatable<Channel>
{
    private static readonly string[] ProtectedPrefixes = ["private-encrypted-", "private-", "presence-"];

    public Channel(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RequireSafeName(name);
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
    /// <remarks>
    /// Control characters are refused in every name.
    /// Other characters outside ASCII are refused only in front of a prefix or inside it, where they hide that the channel is public.
    /// </remarks>
    internal static void RequireSafeName(string channelName)
    {
        ArgumentNullException.ThrowIfNull(channelName);
        if (channelName.Any(char.IsControl))
            throw new ArgumentException($"Channel '{ShowHidden(channelName)}' contains a control character.", nameof(channelName));

        var ascii = string.Concat(channelName.Where(char.IsAscii)).Trim();
        var prefix = ProtectedPrefixes.FirstOrDefault(candidate => ascii.StartsWith(candidate, StringComparison.OrdinalIgnoreCase));
        if (prefix is not null && (channelName.Trim().Length != channelName.Length || !channelName.StartsWith(prefix, StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                $"Channel '{ShowHidden(channelName)}' is not a valid '{prefix}' channel. "
                + "Start the name with the prefix in lowercase, without spaces around the name.", nameof(channelName));
        }
    }

    private static string ShowHidden(string channelName) => string.Concat(channelName.EnumerateRunes().Select(static rune =>
        rune.IsAscii && !Rune.IsControl(rune) ? rune.ToString() : $"<U+{rune.Value:X4}>"));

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
