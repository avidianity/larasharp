namespace Larasharp.Framework.Authorization.Contracts;

/// <summary>Resolves the current <see cref="AccessActor"/> dynamically for the active execution scope.</summary>
public interface IAccessActorResolver
{
    AccessActor Resolve();
}
