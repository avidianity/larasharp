namespace Larasharp.Framework.Support;

public abstract record TypedId<TSelf, TValue>(TValue Value) : IComparable<TSelf>, IComparable
    where TSelf : TypedId<TSelf, TValue>
    where TValue : IComparable<TValue>
{
    public int CompareTo(TSelf? other) => other is null ? 1 : Value.CompareTo(other.Value);

    int IComparable.CompareTo(object? obj) => obj switch
    {
        null => 1,
        TSelf other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type {typeof(TSelf).Name}.", nameof(obj)),
    };

    public static bool operator <(TypedId<TSelf, TValue>? left, TypedId<TSelf, TValue>? right) =>
        left is null ? right is not null : right is not null && left.Value.CompareTo(right.Value) < 0;

    public static bool operator <=(TypedId<TSelf, TValue>? left, TypedId<TSelf, TValue>? right) =>
        left is null || (right is not null && left.Value.CompareTo(right.Value) <= 0);

    public static bool operator >(TypedId<TSelf, TValue>? left, TypedId<TSelf, TValue>? right) =>
        left is not null && (right is null || left.Value.CompareTo(right.Value) > 0);

    public static bool operator >=(TypedId<TSelf, TValue>? left, TypedId<TSelf, TValue>? right) =>
        left is null ? right is null : right is null || left.Value.CompareTo(right.Value) >= 0;
}
