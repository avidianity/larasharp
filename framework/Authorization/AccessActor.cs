using System.Collections.Frozen;

namespace Larasharp.Framework.Authorization;

public abstract class AccessActor
{
    private static readonly FrozenSet<string> EmptyRoles = FrozenSet<string>.Empty;
    private static readonly FrozenDictionary<string, IReadOnlyList<string>> EmptyClaims =
        FrozenDictionary<string, IReadOnlyList<string>>.Empty;

    private protected AccessActor(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }

    /// <summary>True when this actor represents an unauthenticated guest caller.</summary>
    public bool IsGuest => this is GuestActor;

    /// <summary>Gets the roles assigned to this actor.</summary>
    public virtual IReadOnlySet<string> Roles => EmptyRoles;

    /// <summary>Gets all claims assigned to this actor, keyed by claim type.</summary>
    public virtual IReadOnlyDictionary<string, IReadOnlyList<string>> Claims => EmptyClaims;

    /// <summary>Returns true when this actor carries <paramref name="role"/>.</summary>
    public bool IsInRole(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        return Roles.Contains(role);
    }

    /// <summary>Returns the first claim value for <paramref name="type"/>, or null when absent.</summary>
    public string? FindClaim(string type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        return Claims.TryGetValue(type, out var values) && values.Count > 0 ? values[0] : null;
    }
}
