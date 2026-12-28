using Larasharp.Framework.Authentication;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.OAuth.Commands;

/// <summary>The key variables of one server and the steps that change them. Every result was loaded, so a server can start with it.</summary>
internal sealed record SigningKeyValues(string? Active, string? Next, IReadOnlyList<string> Previous)
{
    internal static SigningKeyValues From(OAuthOptions options) =>
        new(options.PrivateKey?.Reveal(), options.NextKey?.Reveal(), options.PreviousKeys);

    internal SigningKeyValues Create()
    {
        if (Next is not null || Previous.Count > 0)
            throw new InvalidOperationException("Restore OAUTH_PRIVATE_KEY or clear OAUTH_NEXT_KEY and OAUTH_PREVIOUS_KEYS before creating a new key.");
        return (this with { Active = SigningKeys.Generate() }).Checked();
    }

    /// <summary>Adds a next key that is trusted at once and does not sign yet.</summary>
    /// <exception cref="InvalidOperationException">There is no key to replace, or a next key is waiting.</exception>
    internal SigningKeyValues Prepare()
    {
        if (Next is not null)
            throw new InvalidOperationException("OAUTH_NEXT_KEY is already set. Pass --activate to sign with it.");
        return (Checked() with { Next = SigningKeys.Generate(Active) }).Checked();
    }

    /// <summary>Signs with the next key and keeps the public half of the current one, so its tokens stay valid.</summary>
    /// <exception cref="InvalidOperationException">No next key is waiting.</exception>
    internal SigningKeyValues Activate()
    {
        if (Next is null)
            throw new InvalidOperationException("OAUTH_NEXT_KEY is not set. Pass --prepare first.");
        string[] previous = [SigningKeys.PublicKeyOf(Checked().Active!), .. Previous];
        return new SigningKeyValues(Next, null, [.. previous.Distinct(StringComparer.Ordinal)]).Checked();
    }

    /// <summary>Lists the variables that differ from the earlier values. An empty value clears the variable.</summary>
    internal IEnumerable<(string Name, string Value)> ChangesFrom(SigningKeyValues earlier) =>
        Variables().Except(earlier.Variables());

    private (string Name, string Value)[] Variables() =>
    [
        (OAuthSigningKeys.PrivateKeyName, Active ?? string.Empty),
        (OAuthSigningKeys.NextKeyName, Next ?? string.Empty),
        (OAuthSigningKeys.PreviousKeysName, string.Join(',', Previous)),
    ];

    /// <exception cref="InvalidOperationException">A server cannot start with these keys.</exception>
    internal SigningKeyValues Checked()
    {
        _ = SigningKeys.Load(new OAuthOptions
        {
            PrivateKey = Active is null ? null : new Secret(Active),
            NextKey = Next is null ? null : new Secret(Next),
            PreviousKeys = Previous,
        });
        return this;
    }
}
