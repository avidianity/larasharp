using Larasharp.Framework.Support;
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;

namespace Larasharp.Framework.Validation;

/// <summary>Resolves sibling and nested field values by snake_case JSON name or CLR property name.</summary>
internal static class FieldAccessor
{
    private static readonly ConcurrentDictionary<Type, Dictionary<string, PropertyInfo>> Cache = new();

    public static bool HasField(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type rootType,
        string fieldPath)
    {
        if (string.IsNullOrWhiteSpace(fieldPath)) return false;

        var current = UnwrapType(rootType);
        foreach (var segment in fieldPath.Split('.'))
        {
            if (IsDynamicContainerType(current)) return true;
            if (!TryAdvanceType(current, segment, out current)) return false;
        }

        return true;
    }

    private static bool TryAdvanceType(Type current, string segment, out Type next)
    {
        if (segment == "*" && TryGetSequenceElementType(current, out var elem))
        {
            next = UnwrapType(elem);
            return true;
        }

        if (GetPropertyMap(current).TryGetValue(segment, out var property))
        {
            next = UnwrapType(property.PropertyType);
            return true;
        }

        next = current;
        return false;
    }

    private static Type UnwrapType(Type type)
    {
        var unwrapped = PatchFieldType.ValueType(type) ?? type;
        return Nullable.GetUnderlyingType(unwrapped) ?? unwrapped;
    }

    public static bool TryGetValue(object? instance, string fieldName, out object? value)
    {
        if (instance is null || string.IsNullOrWhiteSpace(fieldName))
        {
            value = null;
            return false;
        }

        if (instance is DynamicRuleEvaluator.IBranchContext branch)
        {
            return TryGetValue(branch.Parent, fieldName, out value);
        }

        if (instance is DynamicRuleEvaluator.IDynamicFieldBox box)
        {
            return TryGetFromDynamicBox(box, fieldName, out value);
        }

        if (instance is IReadOnlyDictionary<string, object?> or IDictionary<string, object?> or IDictionary)
        {
            return TryGetFromSegments(instance, fieldName.Split('.'), out value);
        }

        return TryGetFromObjectPath(instance, fieldName.Split('.'), out value);
    }

    public static object? GetValue(object? instance, string fieldName) =>
        TryGetValue(instance, fieldName, out var value) ? value : null;

    public static bool MatchesAnyValue(object? actual, IReadOnlyList<object?> expected)
    {
        foreach (var candidate in expected)
        {
            if (ValuesEqual(actual, candidate))
            {
                return true;
            }
        }

        return false;
    }

    public static bool ValuesEqual(object? left, object? right) =>
        StructuralValueComparer.AreEqual(left, right, strict: false, ignoreCase: false);

    internal static bool TryGetSegment(object? container, string segment, out object? value) =>
        TryGetFromMap(container, segment, out value) || TryGetFromSequence(container, segment, out value);

    internal static bool TryGetSequenceElementType(Type type, out Type elementType)
    {
        if (type == typeof(string)) { elementType = typeof(object); return false; }
        if (type.IsArray && type.GetElementType() is { } elem) { elementType = elem; return true; }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            elementType = type.GetGenericArguments()[0];
            return true;
        }

        var iface = type.GetInterfaces().FirstOrDefault(static i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (iface is not null) { elementType = iface.GetGenericArguments()[0]; return true; }
        elementType = typeof(object);
        return false;
    }

    private static bool TryGetFromDynamicBox(DynamicRuleEvaluator.IDynamicFieldBox box, string fieldName, out object? value)
    {
        var segments = DataPathResolver.ResolveSiblingSegments(fieldName, box.WildcardKeys);
        if (box.ItemInstance is not null && TryGetFromObjectPath(box.ItemInstance, segments, out value))
        {
            return true;
        }

        if (TryGetFromSegments(box.Data, segments, out value))
        {
            return true;
        }

        if (box.RootInstance is not null && TryGetFromObjectPath(box.RootInstance, segments, out value))
        {
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryGetFromMap(object? container, string segment, out object? value)
    {
        if (container is IReadOnlyDictionary<string, object?> ro && ro.TryGetValue(segment, out value)) return true;
        if (container is IDictionary<string, object?> rw && rw.TryGetValue(segment, out value)) return true;
        if (container is IDictionary nonGeneric && nonGeneric.Contains(segment))
        {
            value = nonGeneric[segment];
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryGetFromSequence(object? container, string segment, out object? value)
    {
        if (!int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var idx))
        {
            value = null;
            return false;
        }

        if (container is IList list && idx >= 0 && idx < list.Count)
        {
            value = list[idx];
            return true;
        }

        if (container is IEnumerable enumerable and not string)
        {
            return TryGetEnumerableAt(enumerable, idx, out value);
        }

        value = null;
        return false;
    }

    private static bool TryGetFromObjectPath(object instance, string[] segments, out object? value)
    {
        object? current = instance;
        foreach (var segment in segments)
        {
            if (current is null) { value = null; return false; }
            if (TryGetSegment(current, segment, out var containerChild)) { current = containerChild; continue; }
            if (IsNonTraversableObject(current)) { value = null; return false; }

            var properties = GetPropertyMap(current.GetType());
            if (!properties.TryGetValue(segment, out var property)) { value = null; return false; }
            current = property.GetValue(current);
            if (PatchFieldType.TryUnwrap(current, out var isSet, out var unwrapped))
            {
                if (!isSet) { value = null; return false; }
                current = unwrapped;
            }
        }

        value = current;
        return true;
    }

    private static readonly HashSet<Type> NonTraversableTypes =
    [
        typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly),
        typeof(TimeSpan), typeof(Guid), typeof(Ulid), typeof(decimal), typeof(Uri),
    ];

    private static bool IsNonTraversableObject(object value)
    {
        if (value is IEnumerable or IFormFile or Stream)
        {
            return true;
        }

        var type = value.GetType();
        return type.IsPrimitive || type.IsEnum || NonTraversableTypes.Contains(type) || IsFrameworkNamespace(type.Namespace);
    }

    private static bool IsFrameworkNamespace(string? ns) =>
        ns is "System"
        || (ns is not null && (ns.StartsWith("System.", StringComparison.Ordinal) || ns.StartsWith("Microsoft.AspNetCore.Http", StringComparison.Ordinal)));

    private static bool TryGetFromSegments(object? root, string[] segments, out object? value)
    {
        object? current = root;
        foreach (var segment in segments)
        {
            if (!TryGetSegment(current, segment, out current))
            {
                value = null;
                return false;
            }
        }

        value = current;
        return true;
    }

    private static bool TryGetEnumerableAt(IEnumerable enumerable, int targetIndex, out object? value)
    {
        var i = 0;
        foreach (var item in enumerable)
        {
            if (i == targetIndex) { value = item; return true; }
            i++;
        }

        value = null;
        return false;
    }

    private static bool IsDynamicContainerType(Type type) =>
        type == typeof(object)
        || typeof(IDictionary).IsAssignableFrom(type)
        || (type.IsGenericType && type.GetGenericTypeDefinition() is var def
            && (def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>)));

    [UnconditionalSuppressMessage("Trimming", "IL2067:Target parameter argument does not satisfy DynamicallyAccessedMembersAttribute", Justification = "Request DTOs retain public properties for JSON serialization and validation.")]
    private static Dictionary<string, PropertyInfo> GetPropertyMap(Type type) =>
        Cache.GetOrAdd(type, BuildPropertyMap);

    private static Dictionary<string, PropertyInfo> BuildPropertyMap(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type)
    {
        var map = new Dictionary<string, PropertyInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;
            map.TryAdd(ValidationSetup.MemberJsonName(property), property);
            map.TryAdd(property.Name, property);
        }

        return map;
    }
}
