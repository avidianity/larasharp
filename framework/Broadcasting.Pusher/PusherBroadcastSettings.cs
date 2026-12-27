using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting;

/// <summary>The settings of the Pusher and Reverb broadcast drivers.</summary>
public sealed record PusherBroadcastSettings(
    PusherBroadcastOptions? Pusher = null,
    PusherBroadcastOptions? Reverb = null) : ISettings<PusherBroadcastSettings>
{
    /// <inheritdoc />
    public static string Section => "broadcasting.pusher";

    /// <inheritdoc />
    public static PusherBroadcastSettings Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(
            ReadGroup(env, "PUSHER_", defaultScheme: "https", defaultHost: null, defaultPort: null),
            ReadGroup(env, "REVERB_", defaultScheme: "http", defaultHost: "localhost", defaultPort: 8080));
    }

    /// <summary>Checks the selected driver settings and validates any present Pusher or Reverb endpoint settings.</summary>
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var selected = services.GetService<BroadcastOptions>()?.Default;
        if (selected == "pusher")
            CheckGroup("PUSHER_", Pusher);
        else if (Pusher is not null)
            CheckEndpoint("PUSHER_", Pusher);

        if (selected == "reverb")
            CheckGroup("REVERB_", Reverb);
        else if (Reverb is not null)
            CheckEndpoint("REVERB_", Reverb);
    }

    private static PusherBroadcastOptions? ReadGroup(
        Env env,
        string prefix,
        string defaultScheme,
        string? defaultHost,
        int? defaultPort)
    {
        var appId = env.OptionalString(prefix + "APP_ID");
        var key = env.OptionalString(prefix + "APP_KEY");
        var secret = env.OptionalSecret(prefix + "APP_SECRET");
        var cluster = env.OptionalString(prefix + "APP_CLUSTER");
        var scheme = env.OptionalString(prefix + "SCHEME");
        var host = env.OptionalString(prefix + "HOST");
        var port = env.OptionalInt(prefix + "PORT");
        if (!HasAny(appId, key, secret, cluster, scheme, host, port))
            return null;

        var resolvedScheme = scheme ?? defaultScheme;
        var resolvedPort = port ?? defaultPort ?? DefaultPort(resolvedScheme);
        return new PusherBroadcastOptions(
            appId ?? "",
            key ?? "",
            secret ?? new Secret(""),
            cluster ?? "mt1",
            host ?? defaultHost,
            resolvedPort,
            resolvedScheme);
    }

    private static bool HasAny(params object?[] values) => values.Any(static value => value is not null);

    private static int DefaultPort(string scheme) => scheme == "https" ? 443 : 80;

    private static void CheckGroup(string prefix, PusherBroadcastOptions? options)
    {
        if (options is null)
            throw SettingsError.Missing(prefix + "APP_ID");
        CheckCredentials(prefix, options);
        CheckEndpoint(prefix, options);
    }

    private static void CheckCredentials(string prefix, PusherBroadcastOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.AppId))
            throw SettingsError.Missing(prefix + "APP_ID");
        if (string.IsNullOrWhiteSpace(options.Key))
            throw SettingsError.Missing(prefix + "APP_KEY");
        if (options.Secret.IsEmpty)
            throw SettingsError.Missing(prefix + "APP_SECRET");
    }

    private static void CheckEndpoint(string prefix, PusherBroadcastOptions options)
    {
        if (options.Scheme is not ("http" or "https"))
            throw SettingsError.Of(prefix + "SCHEME", "must be http or https.");
        if (options.Host is not null && Uri.CheckHostName(options.Host) == UriHostNameType.Unknown)
            throw SettingsError.Of(prefix + "HOST", "must be a host name or an IP address.");
        if (options.Port is < 1 or > 65535)
            throw SettingsError.Of(prefix + "PORT", "must be between 1 and 65535.");
    }
}
