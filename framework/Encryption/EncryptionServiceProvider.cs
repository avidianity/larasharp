using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Security.Cryptography;

namespace Larasharp.Framework.Encryption;

/// <summary>Registers the application <see cref="IEncrypter"/> with support for rotated keys and local development fallback.</summary>
public sealed class EncryptionServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<EncryptionOptions>();
        services.AddSingleton<ServerCheck>(CheckServers);
        services.AddTelemetrySource(EncryptionTelemetry.SourceName);
        services.TryAddSingleton<IEncrypter>(static provider =>
        {
            var encrypter = CreateEncrypter(provider);
            return provider.GetService<IIsolationScope>() is null or NullIsolationScope
                ? encrypter
                : new ScopedEncrypter(encrypter, provider.GetRequiredService<IIsolationScope>());
        });
    }

    private static Encrypter CreateEncrypter(IServiceProvider provider)
    {
        var options = provider.RequireSettings<AppOptions>();
        var encryption = provider.RequireSettings<EncryptionOptions>();
        var primaryKey = ResolvePrimaryKey(options, encryption);
        var previousKeys = ParsePreviousKeys(encryption);
        try
        {
            return new Encrypter(primaryKey, encryption.Cipher, previousKeys);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(primaryKey);
            foreach (var previous in previousKeys)
                CryptographicOperations.ZeroMemory(previous);
        }
    }

    private static byte[] ResolvePrimaryKey(AppOptions options, EncryptionOptions encryption)
    {
        if (encryption.Key is not null)
            return Encrypter.ParseKey(encryption.Key.Reveal());

        if (options.IsLocal || options.IsTesting)
            return Encrypter.GenerateKey(encryption.Cipher);

        throw new MissingAppKeyException("No application encryption key has been specified. Run 'key:generate' or set APP_KEY.");
    }

    private static byte[][] ParsePreviousKeys(EncryptionOptions encryption)
    {
        if (encryption.PreviousKeys.Count == 0)
            return [];

        var parsed = new byte[encryption.PreviousKeys.Count][];
        for (var i = 0; i < encryption.PreviousKeys.Count; i++)
            parsed[i] = Encrypter.ParseKey(encryption.PreviousKeys[i].Reveal());
        return parsed;
    }

    private static void CheckServers(IServiceProvider services, ServerIssues issues)
    {
        if (services.GetRequiredService<EncryptionOptions>().Key is null)
        {
            issues.Add(
                "APP_KEY",
                "APP_KEY is not configured, so each server generates a different random encryption key.",
                "Run 'key:generate' or set APP_KEY to the same base64 key across all servers.");
        }
    }
}
