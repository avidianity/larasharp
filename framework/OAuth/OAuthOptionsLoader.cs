using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.OAuth;

/// <summary>Reads the <c>OAUTH_*</c> environment variables.</summary>
internal static class OAuthOptionsLoader
{
    internal const string PrivateKeyName = "OAUTH_PRIVATE_KEY";
    internal const string NextKeyName = "OAUTH_NEXT_KEY";
    internal const string PreviousKeysName = "OAUTH_PREVIOUS_KEYS";

    internal static OAuthOptions Load(ApplicationOptions? application)
    {
        var options = new OAuthOptions();
        if (application is null)
            return options;
        options.Issuer = (Read(application, "OAUTH_ISSUER") ?? application.App.Url?.AbsoluteUri ?? string.Empty).TrimEnd('/');
        if (Read(application, "OAUTH_CONSENT_URL") is { } consent)
            options.ConsentUrl = Uri.TryCreate(consent, UriKind.Absolute, out var url) ? url : throw new InvalidDataException("OAUTH_CONSENT_URL");
        if (Read(application, PrivateKeyName) is { } key)
            options.PrivateKey = new Secret(key);
        if (Read(application, NextKeyName) is { } next)
            options.NextKey = new Secret(next);
        options.PreviousKeys = SplitKeys(Read(application, PreviousKeysName));
        return options;
    }

    internal static string[] SplitKeys(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Read(ApplicationOptions application, string name) =>
        application.Raw.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
