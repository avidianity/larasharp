namespace Larasharp.Framework.Support;

public sealed record EntityId<T>
{
    public EntityId(Guid value)
    {
        if (value.Version != 7 || value.Variant is < 8 or > 11)
            throw new ArgumentException("Expected a UUID v7.", nameof(value));
        Value = value;
    }

    public Guid Value { get; }
}
