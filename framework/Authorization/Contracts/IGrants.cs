namespace Larasharp.Framework.Authorization.Contracts;

public interface IGrants
{
    ValueTask<bool> AllowsAsync(AccessActor actor, string permission, CancellationToken cancellationToken);
}
