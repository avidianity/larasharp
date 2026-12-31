using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Matches broadcast channel names against registered <c>{param}</c> patterns.</summary>
public sealed partial class BroadcastChannelRegistry : IBroadcastChannelRegistry
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private readonly Lock gate = new();
    private readonly List<Registration> registrations = [];

    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterTokenRegex();

    /// <inheritdoc />
    public void Channel(
        string pattern,
        Func<ClaimsPrincipal, IReadOnlyDictionary<string, string>, CancellationToken, Task<object?>> authorizer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(authorizer);
        Register(pattern, (_, user, parameters, token) => authorizer(user, parameters, token));
    }

    /// <inheritdoc />
    public void Channel(
        string pattern,
        Func<ClaimsPrincipal, IReadOnlyDictionary<string, string>, bool> authorizer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        ArgumentNullException.ThrowIfNull(authorizer);
        Register(pattern, (_, user, parameters, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<object?>(authorizer(user, parameters));
        });
    }

    /// <inheritdoc />
    public void Channel<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TChannel>(string pattern)
        where TChannel : class, IBroadcastChannel
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        Register(pattern, (services, user, parameters, token) =>
        {
            var handler = ActivatorUtilities.GetServiceOrCreateInstance<TChannel>(services);
            return handler.JoinAsync(user, parameters, token);
        });
    }

    /// <inheritdoc />
    public bool TryMatch(string channelName, out BroadcastChannelMatch match)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        var prefix = ExtractPrefix(channelName);
        var normalized = Broadcasting.Channel.NormalizeName(channelName);
        Registration[] snapshot;
        lock (gate)
            snapshot = [.. registrations];

        foreach (var entry in snapshot)
        {
            if (entry.Prefix is not null && !string.Equals(entry.Prefix, prefix, StringComparison.Ordinal))
                continue;
            var result = entry.Matcher.Match(normalized);
            if (!result.Success)
                continue;
            var parameters = new Dictionary<string, string>(entry.ParameterNames.Length, StringComparer.Ordinal);
            foreach (var name in entry.ParameterNames)
                parameters[name] = result.Groups[name].Value;
            match = new BroadcastChannelMatch(entry.Pattern, parameters, entry.InvokeAsync);
            return true;
        }

        match = null!;
        return false;
    }

    private void Register(
        string pattern,
        Func<IServiceProvider, ClaimsPrincipal, IReadOnlyDictionary<string, string>, CancellationToken, Task<object?>> invokeAsync)
    {
        var prefix = ExtractPrefix(pattern);
        var normalized = Broadcasting.Channel.NormalizeName(pattern);
        var (matcher, names) = Compile(normalized);
        var registration = new Registration(normalized, prefix, matcher, names, invokeAsync);

        lock (gate)
        {
            var existing = registrations.FindIndex(item =>
                string.Equals(item.Pattern, normalized, StringComparison.Ordinal)
                && string.Equals(item.Prefix, prefix, StringComparison.Ordinal));
            if (existing >= 0)
                registrations[existing] = registration;
            else
                registrations.Add(registration);
        }
    }

    private static string? ExtractPrefix(string channelName)
    {
        if (channelName.StartsWith("private-encrypted-", StringComparison.Ordinal))
            return "private-encrypted-";
        if (channelName.StartsWith("private-", StringComparison.Ordinal))
            return "private-";
        if (channelName.StartsWith("presence-", StringComparison.Ordinal))
            return "presence-";
        return null;
    }

    private static (Regex Matcher, string[] Names) Compile(string pattern)
    {
        var builder = new StringBuilder("^");
        var names = new List<string>();
        var cursor = 0;

        foreach (Match token in ParameterTokenRegex().Matches(pattern))
        {
            if (token.Index > cursor)
                builder.Append(Regex.Escape(pattern[cursor..token.Index]));
            var name = token.Groups[1].Value;
            names.Add(name);
            builder.Append("(?<").Append(name).Append(">[^.]+)");
            cursor = token.Index + token.Length;
        }

        if (cursor < pattern.Length)
            builder.Append(Regex.Escape(pattern[cursor..]));
        builder.Append('$');

        var regex = new Regex(builder.ToString(), RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout);
        return (regex, [.. names]);
    }

    private sealed record Registration(
        string Pattern,
        string? Prefix,
        Regex Matcher,
        string[] ParameterNames,
        Func<IServiceProvider, ClaimsPrincipal, IReadOnlyDictionary<string, string>, CancellationToken, Task<object?>> InvokeAsync);
}
