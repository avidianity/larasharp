using FluentValidation.Results;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Support;
using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;

namespace Larasharp.Framework.Validation;

/// <summary>Scans bound request graphs for non-nullable <see cref="PatchField{T}"/> values explicitly set to <c>null</c>.</summary>
internal static class PatchNullScanner
{
    private static readonly ConcurrentDictionary<Type, PatchMember[]> PatchMembers = new();
    private static readonly ConcurrentDictionary<Type, PatchAccessor> PatchAccessors = new();

    private static readonly HashSet<Type> LeafTypes =
    [
        typeof(string), typeof(decimal), typeof(DateTime), typeof(DateTimeOffset),
        typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan), typeof(Guid), typeof(Ulid),
        typeof(Uri), typeof(byte[]),
    ];

    public static void AddFailures(object value, List<ValidationFailure> failures, MessageCatalog messages, bool stopOnFirst = false)
    {
        var existing = failures.Select(failure => ErrorTranslation.FieldKey(failure.PropertyName)).ToHashSet(StringComparer.Ordinal);
        var context = new PatchScan(existing, new HashSet<object>(ReferenceEqualityComparer.Instance), failures, messages, stopOnFirst);
        ScanValue(value, string.Empty, string.Empty, null, context);
    }

    private static void ScanValue(object value, string path, string label, NullabilityInfo? nullability, PatchScan context)
    {
        if (context.ShouldStop)
            return;
        var type = value.GetType();
        if (PatchFieldType.IsPatchField(type))
        {
            ScanPatch(value, type, path, label, nullability, context);
            return;
        }
        if (IsLeaf(type) || (!type.IsValueType && !context.Visited.Add(value)))
            return;
        ScanComposite(value, type, path, label, nullability, context);
    }

    private static void ScanComposite(
        object value, Type type, string path, string label, NullabilityInfo? nullability, PatchScan context)
    {
        if (value is IDictionary map)
        {
            ScanDictionary(map, path, nullability, context);
            return;
        }
        if (TryScanReadOnlyDictionary(value, type, path, nullability, context))
            return;
        if (value is IEnumerable items)
        {
            ScanSequence(items, path, label, nullability, context);
            return;
        }
        foreach (var member in PatchMembers.GetOrAdd(type, BuildPatchMembers))
        {
            if (member.Property.GetValue(value) is { } raw)
                ScanValue(raw, JoinPath(path, member.Field), member.Field, member.Nullability, context);
        }
    }

    private static void ScanPatch(
        object value, Type type, string path, string label, NullabilityInfo? nullability, PatchScan context)
    {
        var accessor = PatchAccessors.GetOrAdd(type, BuildPatchAccessor);
        if (!(bool)accessor.IsSet.GetValue(value)!)
            return;

        var inner = accessor.Value.GetValue(value);
        var innerNullability = GenericArg(nullability, 0);
        if (inner is not null)
        {
            ScanValue(inner, path, label, innerNullability, context);
            return;
        }

        if (innerNullability is { ReadState: NullabilityState.NotNull } && context.Existing.Add(path))
        {
            var message = context.Messages.Format("http-validation.NotNullValidator", ("PropertyName", label.Replace('_', ' ')));
            context.Failures.Add(new ValidationFailure(path, message));
        }
    }

    private static void ScanDictionary(IDictionary map, string prefix, NullabilityInfo? nullability, PatchScan context)
    {
        var valueInfo = GenericArg(nullability, 1);
        foreach (DictionaryEntry entry in map)
        {
            var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture)!;
            if (entry.Value is not null)
                ScanValue(entry.Value, JoinPath(prefix, key), key, valueInfo, context);
        }
    }

    private static bool TryScanReadOnlyDictionary(
        object value, Type type, string prefix, NullabilityInfo? nullability, PatchScan context)
    {
        if (!IsReadOnlyDictionary(type) || value is not IEnumerable entries)
            return false;

        var valueInfo = GenericArg(nullability, 1);
        PropertyInfo? keyProperty = null;
        PropertyInfo? valueProperty = null;
        foreach (var entry in entries)
        {
            if (entry is null)
                continue;
            var entryType = entry.GetType();
            keyProperty ??= entryType.GetProperty("Key");
            valueProperty ??= entryType.GetProperty("Value");
            if (keyProperty is null || valueProperty is null)
                return false;
            var key = Convert.ToString(keyProperty.GetValue(entry), CultureInfo.InvariantCulture)!;
            if (valueProperty.GetValue(entry) is { } entryValue)
                ScanValue(entryValue, JoinPath(prefix, key), key, valueInfo, context);
        }

        return true;
    }

    private static bool IsReadOnlyDictionary(Type type) =>
        type.GetInterfaces().Any(iface => iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>));

    private static void ScanSequence(IEnumerable items, string prefix, string label, NullabilityInfo? nullability, PatchScan context)
    {
        var elementInfo = nullability is null ? null : nullability.ElementType ?? GenericArg(nullability, 0);
        var index = 0;
        foreach (var item in items)
        {
            if (item is not null)
                ScanValue(item, JoinPath(prefix, index.ToString(CultureInfo.InvariantCulture)), label, elementInfo, context);
            index++;
        }
    }

    private static NullabilityInfo? GenericArg(NullabilityInfo? nullability, int index) =>
        nullability is { GenericTypeArguments: var args } && index < args.Length ? args[index] : null;

    private static PatchAccessor BuildPatchAccessor(Type type) => new(
        type.GetProperty(nameof(PatchField<object>.IsSet))!,
        type.GetProperty(nameof(PatchField<object>.Value))!);

    private static PatchMember[] BuildPatchMembers(Type type)
    {
        var nullability = new NullabilityInfoContext();
        var results = new List<PatchMember>();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
                continue;
            var propertyType = property.PropertyType;
            if (!PatchFieldType.IsPatchField(propertyType) && IsLeaf(propertyType))
                continue;
            results.Add(new PatchMember(property, ValidationSetup.MemberJsonName(property), nullability.Create(property)));
        }

        return [.. results];
    }

    private static string JoinPath(string prefix, string segment) =>
        prefix.Length == 0 ? segment : prefix + "." + segment;

    private static bool IsLeaf(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.IsPrimitive || underlying.IsEnum || LeafTypes.Contains(underlying);
    }

    private readonly record struct PatchScan(
        HashSet<string> Existing,
        HashSet<object> Visited,
        List<ValidationFailure> Failures,
        MessageCatalog Messages,
        bool StopOnFirst)
    {
        public bool ShouldStop => StopOnFirst && Failures.Count > 0;
    }

    private sealed record PatchMember(PropertyInfo Property, string Field, NullabilityInfo Nullability);

    private sealed record PatchAccessor(PropertyInfo IsSet, PropertyInfo Value);
}
