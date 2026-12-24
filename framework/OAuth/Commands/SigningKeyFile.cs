using Larasharp.Framework.Configuration;
using Larasharp.Framework.OAuth.Tokens;

namespace Larasharp.Framework.OAuth.Commands;

/// <summary>Creates and rotates the signing key in the environment file of the application.</summary>
internal sealed class SigningKeyFile(string root)
{
    private readonly string path = Path.Combine(root, ".env");

    internal bool Exists => File.Exists(path);

    /// <summary>Writes a new key. A replaced key stays trusted through its public half, so its tokens stay valid.</summary>
    /// <returns>False when a key exists and <paramref name="rotate"/> is off.</returns>
    internal bool Write(bool rotate)
    {
        FileProtection.Check(path);
        var content = File.ReadAllText(path);
        var current = EnvironmentText.Read(content, OAuthOptionsLoader.PrivateKeyName);
        if (!string.IsNullOrEmpty(current))
        {
            if (!rotate)
                return false;
            var previous = Retire(current, EnvironmentText.Read(content, OAuthOptionsLoader.PreviousKeysName));
            content = EnvironmentText.Upsert(content, OAuthOptionsLoader.PreviousKeysName, previous);
        }

        content = EnvironmentText.Upsert(content, OAuthOptionsLoader.PrivateKeyName, SigningKeys.Generate());
        FileProtection.WriteOwnerOnly(path, content, overwrite: true);
        return true;
    }

    /// <summary>Puts the public half of the current key in front of the earlier public keys.</summary>
    internal static string Retire(string currentPrivateKey, string? previousKeys) =>
        string.Join(',', OAuthOptionsLoader.SplitKeys(previousKeys).Prepend(SigningKeys.PublicKeyOf(currentPrivateKey)));
}
