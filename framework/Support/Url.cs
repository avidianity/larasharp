using Microsoft.AspNetCore.WebUtilities;
using System.Collections.ObjectModel;
using System.Text;

namespace Larasharp.Framework.Support;

public sealed class Url : IEquatable<Url>
{
    private readonly List<KeyValuePair<string, string>> queryPairs;

    private Url(
        string scheme,
        string host,
        int? port,
        string path,
        List<KeyValuePair<string, string>> queryPairs,
        string? fragment)
    {
        Scheme = scheme;
        Host = host;
        Port = port;
        Path = path;
        this.queryPairs = queryPairs;
        Fragment = fragment;
    }

    public string Scheme { get; }
    public string Host { get; }
    public int? Port { get; }
    public string Path { get; }
    public string? Fragment { get; }

    public IReadOnlyList<string> PathSegments =>
        Path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Query
    {
        get
        {
            var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var pair in queryPairs)
            {
                if (!map.TryGetValue(pair.Key, out var list))
                {
                    list = [];
                    map[pair.Key] = list;
                }
                list.Add(pair.Value);
            }
            var result = new Dictionary<string, IReadOnlyList<string>>(map.Count, StringComparer.Ordinal);
            foreach (var entry in map)
                result[entry.Key] = entry.Value;
            return new ReadOnlyDictionary<string, IReadOnlyList<string>>(result);
        }
    }

    public static Url Of(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !IsHierarchicalUrl(uri, value))
            throw new FormatException($"Value '{value}' is not a valid absolute URL.");
        return Of(uri);
    }

    public static Url Of(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || !IsHierarchicalUrl(uri, uri.AbsoluteUri))
            throw new ArgumentException("Expected an absolute URL with a host.", nameof(uri));

        var parsed = QueryHelpers.ParseQuery(uri.Query);
        var pairs = new List<KeyValuePair<string, string>>();
        foreach (var entry in parsed)
        {
            foreach (var item in entry.Value)
                pairs.Add(new KeyValuePair<string, string>(entry.Key, item ?? string.Empty));
        }

        var fragment = uri.Fragment.Length > 1 ? uri.Fragment[1..] : null;
        return new Url(
            uri.Scheme,
            uri.Host,
            uri.IsDefaultPort ? null : uri.Port,
            uri.AbsolutePath,
            pairs,
            fragment);
    }

    public string? QueryParameter(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (var pair in queryPairs)
        {
            if (string.Equals(pair.Key, key, StringComparison.Ordinal))
                return pair.Value;
        }
        return null;
    }

    public Url WithScheme(string scheme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        var normalized = scheme.Trim();
        var port = IsDefaultPort(normalized, Port) ? null : Port;
        return new Url(normalized, Host, port, Path, ClonePairs(), Fragment);
    }

    public Url WithHost(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return new Url(Scheme, host.Trim(), Port, Path, ClonePairs(), Fragment);
    }

    public Url WithPort(int? port)
    {
        if (port is <= 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be between 1 and 65535.");
        var normalized = IsDefaultPort(Scheme, port) ? null : port;
        return new Url(Scheme, Host, normalized, Path, ClonePairs(), Fragment);
    }

    public Url WithPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var normalized = path.Length == 0 || path[0] == '/' ? path : "/" + path;
        if (normalized.Length == 0)
            normalized = "/";
        return new Url(Scheme, Host, Port, normalized, ClonePairs(), Fragment);
    }

    public Url WithQuery(string key, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        return WithQuery([new KeyValuePair<string, string?>(key, value)]);
    }

    public Url WithQuery(IEnumerable<KeyValuePair<string, string?>> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var updated = ClonePairs();
        foreach (var entry in parameters)
        {
            ArgumentException.ThrowIfNullOrEmpty(entry.Key);
            updated.RemoveAll(pair => string.Equals(pair.Key, entry.Key, StringComparison.Ordinal));
            if (entry.Value is not null)
                updated.Add(new KeyValuePair<string, string>(entry.Key, entry.Value));
        }
        return new Url(Scheme, Host, Port, Path, updated, Fragment);
    }

    public Url WithQueryIfMissing(string key, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        return WithQueryIfMissing([new KeyValuePair<string, string>(key, value)]);
    }

    public Url WithQueryIfMissing(IEnumerable<KeyValuePair<string, string>> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var updated = ClonePairs();
        foreach (var entry in parameters)
        {
            ArgumentException.ThrowIfNullOrEmpty(entry.Key);
            ArgumentNullException.ThrowIfNull(entry.Value);
            if (!updated.Any(pair => string.Equals(pair.Key, entry.Key, StringComparison.Ordinal)))
                updated.Add(entry);
        }
        return new Url(Scheme, Host, Port, Path, updated, Fragment);
    }

    public Url WithoutQuery(params string[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var set = new HashSet<string>(keys, StringComparer.Ordinal);
        var updated = ClonePairs();
        updated.RemoveAll(pair => set.Contains(pair.Key));
        return new Url(Scheme, Host, Port, Path, updated, Fragment);
    }

    public Url ReplaceQuery(IEnumerable<KeyValuePair<string, string>> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var updated = new List<KeyValuePair<string, string>>();
        foreach (var entry in parameters)
        {
            ArgumentException.ThrowIfNullOrEmpty(entry.Key);
            ArgumentNullException.ThrowIfNull(entry.Value);
            updated.Add(entry);
        }
        return new Url(Scheme, Host, Port, Path, updated, Fragment);
    }

    public Url WithFragment(string? fragment)
    {
        var normalized = string.IsNullOrEmpty(fragment) ? null : fragment.TrimStart('#');
        return new Url(Scheme, Host, Port, Path, ClonePairs(), normalized);
    }

    public Uri ToUri() => new(ToString(), UriKind.Absolute);

    public override string ToString()
    {
        var builder = new UriBuilder(Scheme, Host, Port ?? -1, Path)
        {
            Query = BuildQueryString(),
            Fragment = Fragment ?? string.Empty,
        };
        return builder.Uri.AbsoluteUri;
    }

    public bool Equals(Url? other) =>
        other is not null && string.Equals(ToString(), other.ToString(), StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is Url other && Equals(other);

    public override int GetHashCode() => string.GetHashCode(ToString(), StringComparison.Ordinal);

    public static bool operator ==(Url? left, Url? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(Url? left, Url? right) => !(left == right);

    private List<KeyValuePair<string, string>> ClonePairs() => [.. queryPairs];

    private string BuildQueryString()
    {
        if (queryPairs.Count == 0)
            return string.Empty;

        var builder = new StringBuilder();
        for (var i = 0; i < queryPairs.Count; i++)
        {
            if (i > 0)
                builder.Append('&');
            builder.Append(Uri.EscapeDataString(queryPairs[i].Key));
            builder.Append('=');
            builder.Append(Uri.EscapeDataString(queryPairs[i].Value));
        }
        return builder.ToString();
    }

    private static bool IsHierarchicalUrl(Uri uri, string raw) =>
        !string.IsNullOrEmpty(uri.Host)
        && raw.Contains("://", StringComparison.Ordinal)
        && (!uri.IsFile || raw.StartsWith("file:", StringComparison.OrdinalIgnoreCase));

    private static bool IsDefaultPort(string scheme, int? port) =>
        port is null
        || (string.Equals(scheme, "http", StringComparison.OrdinalIgnoreCase) && port == 80)
        || (string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase) && port == 443);
}
