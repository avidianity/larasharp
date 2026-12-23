using Larasharp.Framework.Validation.Rules;
using Larasharp.Framework.Validation.Validators;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Validation;

/// <summary>Validates rule names, Phase-2 boundaries, and rule arguments at compile/parse time.</summary>
internal static class RuleArgumentValidator
{
    private static readonly Dictionary<string, Action<NamedRule, string, Type?, Type?>> NamedValidators = BuildNamedValidators();

    private static readonly HashSet<Type> SupportedStructuredTypes =
    [
        typeof(CustomRule), typeof(EmailRule), typeof(UrlRule), typeof(UuidRule), typeof(DistinctRule),
        typeof(DateConstraintRule), typeof(FileRule), typeof(ImageRule), typeof(DimensionsRule), typeof(PasswordConstraintRule),
        typeof(ExistsRule), typeof(UniqueRule),
    ];

    public static void ValidateDescriptors(
        IReadOnlyList<RuleDescriptor> descriptors,
        string fieldKey,
        Type? modelType,
        Type? secondaryModelType = null,
        Type? propertyType = null)
    {
        foreach (var descriptor in descriptors)
        {
            ValidateOne(descriptor, fieldKey, modelType, secondaryModelType, propertyType);
        }
    }

    public static void ValidateOne(
        RuleDescriptor descriptor,
        string fieldKey,
        Type? modelType,
        Type? secondaryModelType = null,
        Type? propertyType = null)
    {
        switch (descriptor)
        {
            case WhenRule whenRule:
                ValidateDescriptors(whenRule.ThenRules, fieldKey, modelType, secondaryModelType, propertyType);
                ValidateDescriptors(whenRule.OtherwiseRules, fieldKey, modelType, secondaryModelType, propertyType);
                return;
            case AnyOfRule anyOf:
                foreach (var branch in anyOf.Branches)
                    ValidateDescriptors(branch, fieldKey, modelType, secondaryModelType, propertyType);
                return;
            case ForEachRule forEach:
                ValidateForEach(forEach, fieldKey, modelType, secondaryModelType, propertyType);
                return;
            case NamedRule named:
                ValidateNamed(named, fieldKey, modelType, secondaryModelType);
                return;
            default:
                ValidateStructured(descriptor, fieldKey, modelType, secondaryModelType);
                return;
        }
    }

    public static decimal ParseRequiredDecimal(NamedRule rule, int index, string fieldKey)
    {
        if (rule.Arguments.Count <= index || rule.Arguments[index] is null)
            throw new ArgumentException($"Rule '{rule.Name}' on field '{fieldKey}' requires a numeric argument at position {index}.");

        var raw = rule.Arguments[index]!;
        if (raw is decimal d) return d;
        if (RulePattern.IsIntegerType(raw.GetType())) return Convert.ToDecimal(raw, CultureInfo.InvariantCulture);

        var text = raw.ToString()?.Trim() ?? string.Empty;
        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            throw new ArgumentException($"Rule '{rule.Name}' on field '{fieldKey}' has invalid numeric argument '{text}'.");

        return parsed;
    }

    public static int ParseRequiredInt(NamedRule rule, int index, string fieldKey, int minValue = int.MinValue)
    {
        var dec = ParseRequiredDecimal(rule, index, fieldKey);
        if (decimal.Truncate(dec) != dec || dec < minValue || dec > int.MaxValue)
            throw new ArgumentException($"Rule '{rule.Name}' on field '{fieldKey}' requires an integer >= {minValue}, got '{dec}'.");

        return (int)dec;
    }

    public static string ParseRequiredString(NamedRule rule, int index, string fieldKey)
    {
        var value = rule.Arguments.Count > index ? rule.Arguments[index]?.ToString()?.Trim() : null;
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"Rule '{rule.Name}' on field '{fieldKey}' requires a non-empty argument at position {index}.");

        return value;
    }

    private static void ValidateForEach(ForEachRule forEach, string fieldKey, Type? modelType, Type? secondaryModelType, Type? propertyType)
    {
        if (modelType is null)
        {
            ValidateDescriptors(forEach.ItemRules, $"{fieldKey}.*", modelType: null);
            return;
        }

        var rootType = secondaryModelType ?? modelType;
        var itemType = propertyType is not null && FieldAccessor.TryGetSequenceElementType(propertyType, out var elem) ? elem : null;
        if (itemType == typeof(object))
        {
            ValidateDescriptors(forEach.ItemRules, $"{fieldKey}.*", modelType: null);
            return;
        }

        ValidateDescriptors(
            forEach.ItemRules,
            $"{fieldKey}.*",
            itemType ?? modelType,
            itemType is null ? secondaryModelType : rootType,
            itemType);
    }

    private static void ValidateStructured(RuleDescriptor descriptor, string fieldKey, Type? modelType, Type? secondaryModelType)
    {
        if (descriptor is FileRule { RequiredEncoding: { } encoding })
        {
            _ = EncodingValidator<object, object>.ResolveStrictEncoding(encoding);
        }

        if (descriptor is DateConstraintRule dateRule)
        {
            foreach (var constraint in dateRule.Constraints)
                EnsureDateOrFieldTarget(constraint.Operator, constraint.Target, fieldKey, modelType, secondaryModelType);
            return;
        }

        if (descriptor is not EnumRuleBase && !SupportedStructuredTypes.Contains(descriptor.GetType()))
            throw new InvalidOperationException($"Unknown validation rule '{descriptor.Name}' on field '{fieldKey}'.");
    }

    private static void ValidateNamed(NamedRule named, string fieldKey, Type? modelType, Type? secondaryModelType)
    {
        if (!NamedValidators.TryGetValue(named.Name, out var validator))
            throw new InvalidOperationException($"Unknown validation rule '{named.Name}' on field '{fieldKey}'.");

        validator(named, fieldKey, modelType, secondaryModelType);
    }

    private static Dictionary<string, Action<NamedRule, string, Type?, Type?>> BuildNamedValidators()
    {
        var map = new Dictionary<string, Action<NamedRule, string, Type?, Type?>>(StringComparer.Ordinal);
        Action<NamedRule, string, Type?, Type?> noop = static (_, _, _, _) => { };

        Register(map, noop,
            "bail", "nullable", "sometimes", "exclude", "required", "filled", "present", "missing",
            "prohibited", "accepted", "declined", "boolean", "string", "numeric", "integer", "array", "list",
            "url", "active_url", "ulid", "ip", "ipv4", "ipv6", "mac_address", "hex_color", "json", "timezone",
            "alpha", "alpha_num", "alpha_dash", "ascii", "lowercase", "uppercase", "confirmed", "distinct",
            "date", "file", "image", "password", "current_password");
        Register(map, ValidateOneOrMore,
            "in", "not_in", "starts_with", "doesnt_start_with", "ends_with", "doesnt_end_with",
            "contains", "doesnt_contain", "in_array_keys", "required_array_keys", "date_format",
            "mimes", "mimetypes", "extensions");
        Register(map, ValidateMultiFields,
            "required_with", "required_with_all", "required_without", "required_without_all",
            "present_with", "present_with_all", "missing_with", "missing_with_all", "prohibits");
        Register(map, ValidateSingleField,
            "same", "different", "gt", "gte", "lt", "lte",
            "required_if_accepted", "required_if_declined", "prohibited_if_accepted", "prohibited_if_declined",
            "exclude_with", "exclude_without");
        Register(map, ValidateDateTarget, "after", "after_or_equal", "before", "before_or_equal", "date_equals");
        Register(map, ValidateFieldAndValues,
            "required_if", "required_unless", "present_if", "present_unless", "missing_if", "missing_unless",
            "prohibited_if", "prohibited_unless", "accepted_if", "declined_if", "exclude_if", "exclude_unless");

        map["in_array"] = ValidateInArrayField;
        map["exists"] = static (r, f, _, _) => RuleOptionParser.ParseDatabaseRule(r, f, isUnique: false);
        map["unique"] = static (r, f, _, _) => RuleOptionParser.ParseDatabaseRule(r, f, isUnique: true);
        map["encoding"] = static (r, f, _, _) => EncodingValidator<object, object>.ResolveStrictEncoding(ParseRequiredString(r, 0, f));
        map["email"] = static (r, f, _, _) => RuleOptionParser.ParseEmailModes(r, f);
        map["dimensions"] = static (r, f, _, _) => RuleOptionParser.ParseDimensions(r, f);
        map["min"] = static (r, f, _, _) => ParseRequiredDecimal(r, 0, f);
        map["max"] = static (r, f, _, _) => ParseRequiredDecimal(r, 0, f);
        map["size"] = static (r, f, _, _) => ParseRequiredDecimal(r, 0, f);
        map["multiple_of"] = static (r, f, _, _) => { if (ParseRequiredDecimal(r, 0, f) == 0m) throw new ArgumentException($"Rule 'multiple_of' on field '{f}' requires a non-zero factor."); };
        map["between"] = static (r, f, _, _) => { if (ParseRequiredDecimal(r, 0, f) > ParseRequiredDecimal(r, 1, f)) throw new ArgumentException($"Rule 'between' on field '{f}' requires min <= max."); };
        map["decimal"] = ValidateDecimal;
        map["digits"] = static (r, f, _, _) => ParseRequiredInt(r, 0, f, 1);
        map["min_digits"] = static (r, f, _, _) => ParseRequiredInt(r, 0, f, 1);
        map["max_digits"] = static (r, f, _, _) => ParseRequiredInt(r, 0, f, 1);
        map["digits_between"] = ValidateDigitsBetween;
        map["regex"] = ValidateRegex;
        map["not_regex"] = ValidateRegex;
        map["uuid"] = static (r, f, _, _) => { if (r.Arguments.Count > 0 && ParseRequiredInt(r, 0, f, 1) > 8) throw new ArgumentException($"Rule 'uuid' on field '{f}' version must be between 1 and 8."); };
        return map;
    }

    private static void Register(Dictionary<string, Action<NamedRule, string, Type?, Type?>> map, Action<NamedRule, string, Type?, Type?> action, params string[] names)
    {
        foreach (var name in names) map[name] = action;
    }

    private static void ValidateOneOrMore(NamedRule rule, string fieldKey, Type? _, Type? _2)
    {
        if (rule.Arguments.Count == 0 || rule.Arguments.All(static a => string.IsNullOrWhiteSpace(a?.ToString())))
            throw new ArgumentException($"Rule '{rule.Name}' on field '{fieldKey}' requires at least one argument.");
    }

    private static void ValidateMultiFields(NamedRule rule, string fieldKey, Type? primary, Type? secondary)
    {
        ValidateOneOrMore(rule, fieldKey, primary, secondary);
        foreach (var arg in rule.Arguments)
        {
            var target = arg?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(target)) EnsureFieldExists(rule.Name, target, fieldKey, primary, secondary);
        }
    }

    private static void ValidateSingleField(NamedRule rule, string fieldKey, Type? primary, Type? secondary) =>
        EnsureFieldExists(rule.Name, ParseRequiredString(rule, 0, fieldKey), fieldKey, primary, secondary);

    private static void ValidateInArrayField(NamedRule rule, string fieldKey, Type? primary, Type? secondary)
    {
        var raw = ParseRequiredString(rule, 0, fieldKey);
        var path = raw.EndsWith(".*", StringComparison.Ordinal) ? raw[..^2] : raw;
        EnsureFieldExists(rule.Name, path, fieldKey, primary, secondary);
    }

    private static void ValidateFieldAndValues(NamedRule rule, string fieldKey, Type? primary, Type? secondary)
    {
        EnsureFieldExists(rule.Name, ParseRequiredString(rule, 0, fieldKey), fieldKey, primary, secondary);
        if (rule.Arguments.Count < 2)
            throw new ArgumentException($"Rule '{rule.Name}' on field '{fieldKey}' requires a target field and at least one value.");
    }

    private static void ValidateDateTarget(NamedRule rule, string fieldKey, Type? primary, Type? secondary) =>
        EnsureDateOrFieldTarget(rule.Name, ParseRequiredString(rule, 0, fieldKey), fieldKey, primary, secondary);

    private static void EnsureDateOrFieldTarget(string ruleName, string target, string fieldKey, Type? primary, Type? secondary)
    {
        if (primary is not null && !RulePattern.IsDateLiteralOrKeyword(target) && !HasField(target, primary, secondary))
            throw new ArgumentException($"Rule '{ruleName}' on field '{fieldKey}' references unknown date or field '{target}' on '{primary.Name}'.");
    }

    private static void EnsureFieldExists(string ruleName, string target, string fieldKey, Type? primary, Type? secondary)
    {
        if (primary is not null && !HasField(target, primary, secondary))
            throw new ArgumentException($"Rule '{ruleName}' on field '{fieldKey}' references unknown field '{target}' on '{primary.Name}'.");
    }

    private static bool HasField(string target, Type primary, Type? secondary) =>
        FieldAccessor.HasField(primary, target) || (secondary is not null && FieldAccessor.HasField(secondary, target));

    private static void ValidateDecimal(NamedRule rule, string fieldKey, Type? _, Type? _2)
    {
        var min = ParseRequiredInt(rule, 0, fieldKey, 0);
        if (rule.Arguments.Count > 1 && ParseRequiredInt(rule, 1, fieldKey, 0) < min)
            throw new ArgumentException($"Rule 'decimal' on field '{fieldKey}' requires min <= max.");
    }

    private static void ValidateDigitsBetween(NamedRule rule, string fieldKey, Type? _, Type? _2)
    {
        var min = ParseRequiredInt(rule, 0, fieldKey, 1);
        if (ParseRequiredInt(rule, 1, fieldKey, 1) < min)
            throw new ArgumentException($"Rule 'digits_between' on field '{fieldKey}' requires min <= max.");
    }

    private static void ValidateRegex(NamedRule rule, string fieldKey, Type? primary, Type? secondary)
    {
        var (pattern, options) = RulePattern.ParseRegex(ParseRequiredString(rule, 0, fieldKey));
        _ = new Regex(pattern, options, TimeSpan.FromSeconds(2));
    }
}
