namespace Larasharp.Framework.Authentication.Contracts;

/// <summary>A guard that tells refused clients more than the plain <c>Bearer</c> scheme, for example where to get a token.</summary>
public interface IChallengingGuard : IAuthGuard
{
    /// <summary>Returns the <c>WWW-Authenticate</c> value for a request that this guard did not accept.</summary>
    string Challenge(AuthRequest request);
}
