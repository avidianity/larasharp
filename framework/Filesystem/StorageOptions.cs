using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Support;
using System.Security.Cryptography;

namespace Larasharp.Framework.Filesystem;

/// <summary>The default disk and the origin and signing key for file links.</summary>
public sealed record StorageOptions(string Disk) : ISettings<StorageOptions>
{
    private Secret? GeneratedKey { get; init; }

    public static string Section => "filesystem";
    public bool Shared { get; init; }
    public Uri? Origin { get; init; }
    public Secret FileKey { get; init; } = new("");
    public bool FileKeyGenerated => ReferenceEquals(FileKey, GeneratedKey);

    /// <summary>Validates the public origin used by signed file links.</summary>
    public Uri FileOrigin => RequireOrigin(Origin);

    public static StorageOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var key = env.Secret("FILESYSTEM_KEY");
        var generated = key.Matches("change-me") ? new Secret(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))) : null;
        return new(env.String("FILESYSTEM_DISK", ""))
        {
            Shared = env.Bool("FILESYSTEM_SHARED", false),
            Origin = ReadOrigin(env),
            FileKey = generated ?? key,
            GeneratedKey = generated,
        };
    }

    /// <summary>Reads only the file origin, including in a router with no storage disk.</summary>
    public static Uri? ReadOrigin(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return env.OptionalUri("FILESYSTEM_URL");
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = FileOrigin;
        if (FileKey.IsEmpty)
            throw SettingsError.Missing("FILESYSTEM_KEY");
        if (FileKeyGenerated && services.GetRequiredService<AppOptions>().Environment is not ("local" or "testing"))
            throw SettingsError.Invalid("FILESYSTEM_KEY");
        var key = FileKey.Reveal();
        if (key.Length != 64 || !key.All(char.IsAsciiHexDigit))
            throw SettingsError.Invalid("FILESYSTEM_KEY");
        services.CheckDriver<IFilesystemDriver>("FILESYSTEM_DISK", Disk);
    }

    /// <summary>Validates the public origin used by signed file links.</summary>
    public static Uri RequireOrigin(Uri? origin)
    {
        if (origin is null)
            throw SettingsError.Missing("FILESYSTEM_URL");
        return origin.IsAbsoluteUri && origin.Scheme == Uri.UriSchemeHttps && origin.UserInfo.Length == 0 && origin.Query.Length == 0
            && origin.Fragment.Length == 0 && origin.AbsolutePath.EndsWith('/', StringComparison.Ordinal)
            ? origin
            : throw SettingsError.Invalid("FILESYSTEM_URL");
    }
}
