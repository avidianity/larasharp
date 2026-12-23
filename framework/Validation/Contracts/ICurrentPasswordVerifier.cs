namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Verifies whether a plaintext password matches the authenticated user's current password.</summary>
public interface ICurrentPasswordVerifier
{
    /// <summary>Returns <see langword="true"/> when <paramref name="password"/> matches the user's current password for <paramref name="guard"/>.</summary>
    ValueTask<bool> VerifyAsync(string password, string? guard, CancellationToken cancellationToken = default);
}
