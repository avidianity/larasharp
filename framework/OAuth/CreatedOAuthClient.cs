using Larasharp.Framework.Support;

namespace Larasharp.Framework.OAuth;

/// <summary>A new client with its secret. Only the hash of the secret is stored, so this is the only time it is available.</summary>
public sealed record CreatedOAuthClient(OAuthClient Client, Secret? Secret);
