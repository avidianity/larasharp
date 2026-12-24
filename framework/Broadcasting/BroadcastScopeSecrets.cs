using System.Text;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Gives every isolation scope its own broadcasting secrets, and returns the configured ones without a scope.</summary>
internal static class BroadcastScopeSecrets
{
    /// <summary>Returns the secret that signs channel authorizations, so no other scope accepts them.</summary>
    internal static Secret Signing(Secret secret, string? isolationScope) =>
        isolationScope is null
            ? secret
            : new Secret(Convert.ToBase64String(IsolationKey.DeriveKey(Encoding.UTF8.GetBytes(secret.Reveal()), isolationScope)));

    /// <summary>Returns the master key of encrypted channels, so equal channel names have other keys in other scopes.</summary>
    internal static Secret? MasterKey(Secret? masterKey, string? isolationScope) =>
        isolationScope is null || masterKey is null
            ? masterKey
            : new Secret(Convert.ToBase64String(IsolationKey.DeriveKey(BroadcastSigning.DecodeMasterKey(masterKey), isolationScope)));
}
