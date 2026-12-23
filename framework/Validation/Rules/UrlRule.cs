namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>url</c> validation.</summary>
public sealed class UrlRule() : RuleDescriptor("url")
{
    private readonly List<string> protocols = [];

    /// <summary>Allowed URI schemes (empty defaults to HTTP and HTTPS).</summary>
    public IReadOnlyList<string> AllowedProtocols => protocols;

    /// <summary>Restricts the URL to the specified schemes (for example <c>http</c>, <c>https</c>).</summary>
    public UrlRule Protocols(params string[] schemes)
    {
        ArgumentNullException.ThrowIfNull(schemes);
        protocols.Clear();
        protocols.AddRange(schemes.Where(static s => !string.IsNullOrWhiteSpace(s)));
        return this;
    }
}
