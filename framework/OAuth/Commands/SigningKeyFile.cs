using Larasharp.Framework.Authentication;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.OAuth.Commands;

/// <summary>Changes the signing keys in the environment file of the application.</summary>
internal sealed class SigningKeyFile(string root)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private readonly string path = Path.Combine(root, ".env");

    internal bool Exists => File.Exists(path);

    /// <summary>Applies one step while no other command can change the keys. A step that throws leaves the file as it was.</summary>
    /// <exception cref="IOException">Another command is still changing the keys when the patience ends.</exception>
    internal async Task ChangeAsync(
        Func<SigningKeyValues, SigningKeyValues> step, CancellationToken cancellationToken, TimeSpan? patience = null)
    {
        var exclusive = await SigningKeyLock.AcquireAsync(root, patience ?? Patience, cancellationToken).ConfigureAwait(false);
        await using var lifetime = exclusive.ConfigureAwait(false);
        FileProtection.Check(path);
        var content = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        string[] names = [OAuthSigningKeys.PrivateKeyName, OAuthSigningKeys.NextKeyName, OAuthSigningKeys.PreviousKeysName];
        var values = names.ToDictionary(static name => name, name => EnvironmentText.Read(content, name) ?? string.Empty, StringComparer.Ordinal);
        var current = SigningKeyValues.From(new SettingsStore(values).Get<OAuthOptions>());
        var changed = step(current).ChangesFrom(current)
            .Aggregate(content, (text, change) => EnvironmentText.Upsert(text, change.Name, change.Value));
        if (changed != content)
            FileProtection.WriteOwnerOnly(path, changed, overwrite: true);
    }

    /// <summary>Writes a first key.</summary>
    /// <returns>False when a key exists.</returns>
    /// <exception cref="InvalidOperationException">The existing keys are not valid, or a next or previous key has no active key.</exception>
    internal async Task<bool> CreateAsync(CancellationToken cancellationToken)
    {
        var isMissing = false;
        await ChangeAsync(keys =>
        {
            isMissing = keys.Active is null;
            return isMissing ? keys.Create() : keys.Checked();
        }, cancellationToken).ConfigureAwait(false);
        return isMissing;
    }
}
