namespace Larasharp.Framework.Authorization.Contracts;

public interface IPolicy<in T>
{
    bool Allows(AccessActor actor, T resource);
}
