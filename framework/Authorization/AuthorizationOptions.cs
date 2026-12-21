namespace Larasharp.Framework.Authorization;

/// <summary>Global configuration for <see cref="Gate"/> evaluation.</summary>
public sealed class AuthorizationOptions
{
    private AuthorizationResponse defaultDenialResponse = AuthorizationResponse.Deny();

    /// <summary>
    /// Response returned when an ability or policy is missing, a boolean policy returns false,
    /// grants reject the actor, or a guest is denied by default.
    /// </summary>
    public AuthorizationResponse DefaultDenialResponse
    {
        get => defaultDenialResponse;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Allowed)
                throw new ArgumentException("DefaultDenialResponse must be a denied response.", nameof(value));
            defaultDenialResponse = value;
        }
    }
}
