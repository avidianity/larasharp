using System.Collections.Frozen;

namespace Larasharp.Framework.Authorization;

public sealed class Actor : AccessActor
{
    private readonly FrozenSet<string> roles;
    private readonly FrozenDictionary<string, IReadOnlyList<string>> claims;

    public Actor(string identifier)
        : this(identifier, null, null)
    {
    }

    public Actor(
        string identifier,
        IEnumerable<string>? roles,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? claims = null)
        : base(identifier)
    {
        this.roles = roles is null
            ? FrozenSet<string>.Empty
            : roles.Where(role => !string.IsNullOrWhiteSpace(role)).ToFrozenSet(StringComparer.Ordinal);
        this.claims = claims is null || claims.Count == 0
            ? FrozenDictionary<string, IReadOnlyList<string>>.Empty
            : claims.ToFrozenDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<string>)[.. pair.Value],
                StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public override IReadOnlySet<string> Roles => roles;

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, IReadOnlyList<string>> Claims => claims;
}
