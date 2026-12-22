using System.Globalization;
using System.Text.Json;

namespace Larasharp.Framework.Context;

internal static class ContextValues
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    internal static string ValidateKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return key;
    }

    internal static object? Expose(object? value) =>
        value is List<object?> stack ? Array.AsReadOnly(stack.ToArray()) : value;

    internal static object? CloneStored(object? value) =>
        value is List<object?> stack ? new List<object?>(stack) : value;

    internal static JsonElement Serialize(object? value) => value switch
    {
        null => JsonSerializer.SerializeToElement<object?>(null, JsonOptions),
        JsonElement element => element.Clone(),
        _ => JsonSerializer.SerializeToElement(value, value.GetType(), JsonOptions),
    };

    internal static object? Deserialize(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => DeserializeNumber(element),
        JsonValueKind.Array => DeserializeArray(element),
        JsonValueKind.Object => DeserializeObject(element),
        _ => null,
    };

    internal static T Convert<T>(object? value, T defaultValue)
    {
        if (value is null)
            return default(T) is null ? default! : defaultValue;

        if (value is T typed)
            return typed;

        if (TryConvertPrimitive<T>(value, out var primitive))
            return primitive;

        return TryConvertJson(value, defaultValue);
    }

    internal static bool AreEqual(object? left, object? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        if (left.Equals(right))
            return true;
        if (TryAsInt64(left, out var leftInt) && TryAsInt64(right, out var rightInt))
            return leftInt == rightInt;
        if (TryAsDouble(left, out var leftFloat) && TryAsDouble(right, out var rightFloat))
            return leftFloat.Equals(rightFloat);
        return false;
    }

    internal static long ToInt64(object? value, string key) =>
        TryAsInt64(value, out var number)
            ? number
            : throw new InvalidOperationException($"Context key '{key}' does not hold an integer value.");

    private static object DeserializeNumber(JsonElement element) =>
        element.TryGetInt64(out var integer) ? (object)integer : element.GetDouble();

    private static List<object?> DeserializeArray(JsonElement element)
    {
        var items = new List<object?>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
            items.Add(Deserialize(item));
        return items;
    }

    private static Dictionary<string, object?> DeserializeObject(JsonElement element)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            map[property.Name] = Deserialize(property.Value);
        return map;
    }

    private static bool TryConvertPrimitive<T>(object value, out T converted)
    {
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        if (value is IConvertible && target.IsPrimitive)
        {
            try
            {
                converted = (T)System.Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException)
            {
                converted = default!;
                return false;
            }
        }
        converted = default!;
        return false;
    }

    private static T TryConvertJson<T>(object value, T defaultValue)
    {
        try
        {
            var element = value is JsonElement existing
                ? existing
                : JsonSerializer.SerializeToElement(value, value.GetType(), JsonOptions);
            var deserialized = element.Deserialize<T>(JsonOptions);
            return deserialized is not null ? deserialized : defaultValue;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException)
        {
            return defaultValue;
        }
    }

    private static bool TryAsInt64(object? value, out long number)
    {
        switch (value)
        {
            case long l:
                number = l;
                return true;
            case int i:
                number = i;
                return true;
            case short s:
                number = s;
                return true;
            case sbyte sb:
                number = sb;
                return true;
            case byte b:
                number = b;
                return true;
            case ushort us:
                number = us;
                return true;
            case uint ui:
                number = ui;
                return true;
            case ulong ul when ul <= long.MaxValue:
                number = (long)ul;
                return true;
            default:
                number = 0;
                return false;
        }
    }

    private static bool TryAsDouble(object? value, out double number)
    {
        switch (value)
        {
            case double d:
                number = d;
                return true;
            case float f:
                number = f;
                return true;
            case decimal m:
                number = (double)m;
                return true;
            default:
                if (TryAsInt64(value, out var integer))
                {
                    number = integer;
                    return true;
                }
                number = 0;
                return false;
        }
    }
}
