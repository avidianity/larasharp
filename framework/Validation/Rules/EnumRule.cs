using System.Globalization;
using System.Text.Json;

namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>Rule.Enum&lt;TEnum&gt;()</c> validation.</summary>
public sealed class EnumRule<TEnum>() : EnumRuleBase(typeof(TEnum))
    where TEnum : struct, Enum
{
    private static readonly Dictionary<string, TEnum> SnakeCaseLookup = BuildSnakeCaseLookup();

    private HashSet<TEnum>? only;
    private HashSet<TEnum>? except;

    /// <summary>Restricts valid values to the specified enum members.</summary>
    public EnumRule<TEnum> Only(params TEnum[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        only = [.. values];
        return this;
    }

    /// <summary>Excludes the specified enum members from being valid.</summary>
    public EnumRule<TEnum> Except(params TEnum[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        except = [.. values];
        return this;
    }

    /// <inheritdoc />
    public override bool IsAllowed(object? value) =>
        Evaluate(value, only, except);

    /// <inheritdoc />
    public override IReadOnlyList<string> GetAllowedNames() =>
        GetAllowedMembers()
            .Select(static member => JsonNamingPolicy.SnakeCaseLower.ConvertName(member.ToString()))
            .ToList();

    /// <inheritdoc />
    public override IReadOnlyList<object?> GetAllowedNumericValues()
    {
        var underlying = Enum.GetUnderlyingType(typeof(TEnum));
        return GetAllowedMembers()
            .Select(member => Convert.ChangeType(member, underlying, CultureInfo.InvariantCulture))
            .Cast<object?>()
            .ToList();
    }

    /// <inheritdoc />
    public override Func<object?, bool> SnapshotPredicate()
    {
        var onlyCopy = only is null ? null : new HashSet<TEnum>(only);
        var exceptCopy = except is null ? null : new HashSet<TEnum>(except);
        return value => Evaluate(value, onlyCopy, exceptCopy);
    }

    private IEnumerable<TEnum> GetAllowedMembers()
    {
        foreach (var member in Enum.GetValues<TEnum>())
        {
            if (only is not null && !only.Contains(member)) continue;
            if (except is not null && except.Contains(member)) continue;
            yield return member;
        }
    }

    private static Dictionary<string, TEnum> BuildSnakeCaseLookup()
    {
        var map = new Dictionary<string, TEnum>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in Enum.GetValues<TEnum>())
        {
            map.TryAdd(JsonNamingPolicy.SnakeCaseLower.ConvertName(member.ToString()), member);
        }

        return map;
    }

    private static bool Evaluate(object? value, HashSet<TEnum>? allowedOnly, HashSet<TEnum>? disallowed)
    {
        if (value is null) return true;
        if (!TryConvert(value, out var parsed) || !Enum.IsDefined(parsed)) return false;
        if (allowedOnly is not null && !allowedOnly.Contains(parsed)) return false;
        return disallowed is null || !disallowed.Contains(parsed);
    }

    private static bool TryConvert(object value, out TEnum parsed)
    {
        if (value is TEnum direct)
        {
            parsed = direct;
            return true;
        }

        if (value is string text)
        {
            return Enum.TryParse(text, ignoreCase: true, out parsed)
                || SnakeCaseLookup.TryGetValue(text, out parsed);
        }

        return TryConvertNumeric(value, out parsed);
    }

    private static bool TryConvertNumeric(object value, out TEnum parsed)
    {
        if (value is not (byte or sbyte or short or ushort or int or uint or long or ulong))
        {
            parsed = default;
            return false;
        }

        try
        {
            var underlying = Convert.ChangeType(value, Enum.GetUnderlyingType(typeof(TEnum)), CultureInfo.InvariantCulture);
            parsed = (TEnum)Enum.ToObject(typeof(TEnum), underlying);
            return true;
        }
        catch (OverflowException)
        {
            parsed = default;
            return false;
        }
    }
}
