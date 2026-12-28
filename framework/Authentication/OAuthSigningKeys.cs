using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Authentication;

/// <summary>Signing material shared by the authorization server and cells that compare keys without installing the server.</summary>
public sealed record OAuthSigningKeys(Secret? Active, Secret? Next, IReadOnlyList<Secret> Previous)
{
    public const string PrivateKeyName = "OAUTH_PRIVATE_KEY";
    public const string NextKeyName = "OAUTH_NEXT_KEY";
    public const string PreviousKeysName = "OAUTH_PREVIOUS_KEYS";

    public static OAuthSigningKeys Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.OptionalSecret(PrivateKeyName), env.OptionalSecret(NextKeyName), env.SecretList(PreviousKeysName));
    }
}
