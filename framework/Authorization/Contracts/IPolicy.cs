namespace Larasharp.Framework.Authorization.Contracts;

public interface IPolicy<in T>
{
    /// <summary>When true, unauthenticated <see cref="GuestActor"/> callers may invoke this policy.</summary>
    bool AllowsGuests => false;

    bool Allows(AccessActor actor, T resource);
}
