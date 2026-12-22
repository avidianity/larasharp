namespace Larasharp.Framework.Authentication.Contracts;

/// <summary>Represents a user or principal capable of being authenticated by an authentication guard.</summary>
public interface IAuthenticatable
{
    /// <summary>Gets the unique identifier for the user.</summary>
    string AuthIdentifier { get; }

    /// <summary>Gets the hashed password for credential verification, if any.</summary>
    string? AuthPassword => null;

    /// <summary>Gets additional claims associated with the user.</summary>
    IReadOnlyDictionary<string, string>? AuthClaims => null;
}
