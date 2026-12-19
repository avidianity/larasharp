using System.Collections.Frozen;

namespace Larasharp.Framework.Configuration;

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
