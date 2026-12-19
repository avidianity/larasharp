using System.Collections.Frozen;

namespace Larasharp.Platform.Core;

public abstract class AccessActor
{
    private protected AccessActor(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }
}

public sealed class Actor(string identifier) : AccessActor(identifier);
public sealed class SystemActor(string operation) : AccessActor(operation);

public interface IGrants
{
    ValueTask<bool> AllowsAsync(AccessActor actor, string permission, CancellationToken cancellationToken);
}

public interface IPolicy<in T>
{
    bool Allows(AccessActor actor, T resource);
}

public sealed class Access(AccessActor actor, IGrants grants, IEnumerable<string> permissions)
{
    private readonly AccessActor actor = actor ?? throw new ArgumentNullException(nameof(actor));
    private readonly IGrants grants = grants ?? throw new ArgumentNullException(nameof(grants));
    private readonly FrozenSet<string> known = permissions.ToFrozenSet(StringComparer.Ordinal);

    public async ValueTask DemandAsync<T>(string permission, T resource, IPolicy<T> policy,
        CancellationToken cancellationToken = default) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(resource);
        if (!known.Contains(permission) || !policy.Allows(actor, resource)
            || !await grants.AllowsAsync(actor, permission, cancellationToken).ConfigureAwait(false))
            throw new UnauthorizedAccessException();
    }
}

public sealed class Setting<T> where T : notnull
{
    private readonly FrozenSet<T> allowed;

    public Setting(string name, T defaultValue, IEnumerable<T> permitted)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        allowed = permitted.ToFrozenSet();
        DefaultValue = Validate(defaultValue);
    }

    public string Name { get; }
    public T DefaultValue { get; }

    public T Validate(T value) => allowed.Contains(value)
        ? value : throw new ArgumentOutOfRangeException(nameof(value), Name);
}
