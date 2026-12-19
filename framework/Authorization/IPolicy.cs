namespace Larasharp.Framework.Authorization;

public interface IPolicy<in T>
{
    bool Allows(AccessActor actor, T resource);
}
