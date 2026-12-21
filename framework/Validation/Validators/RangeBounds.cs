using FluentValidation;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Shared bound validation and message-argument helper for range validators (file sizes and digits).</summary>
internal readonly record struct RangeBounds(long? Min, long? Max, bool Exact)
{
    public static RangeBounds Create(long? min, long? max, bool exact, bool allowZero)
    {
        ValidateBound(min, nameof(min), allowZero);
        ValidateBound(max, nameof(max), allowZero);
        if (min is { } lo && max is { } hi && hi < lo)
        {
            throw new ArgumentOutOfRangeException(nameof(max), max, "Maximum must not be less than minimum.");
        }

        return new RangeBounds(min, max, exact);
    }

    public string SelectName(string exactName, string betweenName, string minName, string maxName) =>
        (Min, Max, Exact) switch
        {
            (not null, not null, true) => exactName,
            (not null, not null, false) => betweenName,
            (not null, null, _) => minName,
            _ => maxName,
        };

    public bool Contains<T>(ValidationContext<T> context, long actual, string minKey, string maxKey, string exactKey)
    {
        if (Min is { } lo)
            context.MessageFormatter.AppendArgument(minKey, lo);
        if (Max is { } hi)
            context.MessageFormatter.AppendArgument(maxKey, hi);
        if (Exact && Min is { } expected)
            context.MessageFormatter.AppendArgument(exactKey, expected);

        return (!Min.HasValue || actual >= Min.Value) && (!Max.HasValue || actual <= Max.Value);
    }

    private static void ValidateBound(long? value, string name, bool allowZero)
    {
        if (value is { } bound && (allowZero ? bound < 0 : bound <= 0))
        {
            throw new ArgumentOutOfRangeException(name, bound, allowZero ? "Bound must not be negative." : "Bound must be greater than zero.");
        }
    }
}
