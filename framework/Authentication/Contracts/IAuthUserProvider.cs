namespace Larasharp.Framework.Authentication.Contracts;

/// <summary>Retrieves authenticatable users by identifier or credential set.</summary>
public interface IAuthUserProvider
{
    /// <summary>Finds a user by their unique authentication identifier.</summary>
    Task<IAuthenticatable?> FindByIdAsync(string identifier, CancellationToken cancellationToken = default);

    /// <summary>Finds a user matching the supplied lookup credentials.</summary>
    Task<IAuthenticatable?> FindByCredentialsAsync(
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken = default);
}
