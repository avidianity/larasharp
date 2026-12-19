namespace Larasharp.Framework.Authorization;

public interface IGrants
{
    ValueTask<bool> AllowsAsync(AccessActor actor, string permission, CancellationToken cancellationToken);
}
