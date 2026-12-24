using FluentValidation;
using Larasharp.Framework.Support;
using Larasharp.Framework.Validation.Rules;
using Larasharp.Framework.Validation.Validators;
using System.Collections;
using System.Globalization;
using System.Net.Sockets;

namespace Larasharp.Framework.Validation;

/// <summary>Compiles named string format, membership, collection, date, and file rules.</summary>
internal static class FormatRuleCompiler
{
    public static List<(IRuleBuilderOptions<T, TProperty> Builder, string RuleName)>? TryApply<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule named,
        string fieldKey,
        IReadOnlyDictionary<string, string> attributes,
        bool skipEmpty) =>
        NamedDispatch<T, TProperty>.Handlers.TryGetValue(named.Name, out var handler)
            ? handler(rule, named, fieldKey, attributes, skipEmpty)
            : null;

    internal static List<(IRuleBuilderOptions<T, TProperty> Builder, string RuleName)> ApplyEmail<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        bool strict,
        bool asciiFilter,
        bool filterUnicode,
        bool validateDns,
        bool spoofCheck,
        string fieldKey,
        bool skipEmpty)
    {
        var modeValidator = RequireString(rule, "email", fieldKey,
            r => r.SetValidator(new EmailModeValidator<T>(strict, asciiFilter, filterUnicode, spoofCheck, skipEmpty)));
        if (!validateDns)
        {
            return [(modeValidator, "email")];
        }

        var dnsValidator = RequireString(rule, "email", fieldKey,
            r => r.SetAsyncValidator(new EmailDnsValidator<T>(skipEmpty)));
        return [(modeValidator, "email"), (dnsValidator, "email")];
    }

    internal static IRuleBuilderOptions<T, TProperty> ApplyUrl<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string[] protocols,
        string fieldKey,
        bool skipEmpty) =>
        RequireString(rule, "url", fieldKey, r =>
            protocols.Length > 0
                ? r.SetValidator(new UrlValidator<T>(protocols, skipEmpty))
                : r.SetValidator(new UrlValidator<T>(requireHttps: false, skipEmpty)));

    internal static IRuleBuilderOptions<T, TProperty> ApplyUuid<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        int? version,
        string fieldKey,
        bool skipEmpty) =>
        RequireString(rule, "uuid", fieldKey, r => r.SetValidator(new UuidValidator<T>(version, skipEmpty)));

    internal static IRuleBuilderOptions<T, TProperty> ApplyDistinct<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        bool strict,
        bool ignoreCase,
        string fieldKey)
    {
        if (!typeof(IEnumerable).IsAssignableFrom(typeof(TProperty)) || typeof(TProperty) == typeof(string))
        {
            throw new InvalidOperationException($"Validation rule 'distinct' cannot be applied to field '{fieldKey}' of type '{typeof(TProperty).Name}'.");
        }

        var comparer = new DistinctComparer(strict, ignoreCase);
        return (IRuleBuilderOptions<T, TProperty>)(object)((IRuleBuilder<T, IEnumerable?>)(object)rule).UniqueItems(comparer);
    }

    internal static IRuleBuilderOptions<T, TProperty> ApplyDateCompare<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string op,
        string target,
        IReadOnlyDictionary<string, string> attributes,
        bool skipEmpty) =>
        rule.SetValidator(new DynamicDateComparisonValidator<T, TProperty>(op, target, ResolveOtherLabel(attributes, target), skipEmpty));

    internal static IRuleBuilderOptions<T, TProperty> RequireString<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string ruleName,
        string fieldKey,
        Func<IRuleBuilder<T, string?>, IRuleBuilderOptions<T, string?>> apply) =>
        RequireType(rule, typeof(TProperty) == typeof(string), ruleName, fieldKey, apply);

    internal static IRuleBuilderOptions<T, TProperty> RequireFile<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string ruleName,
        string fieldKey,
        Func<IRuleBuilder<T, IFormFile?>, IRuleBuilderOptions<T, IFormFile?>> apply) =>
        RequireType(rule, typeof(IFormFile).IsAssignableFrom(typeof(TProperty)), ruleName, fieldKey, apply);

    private static IRuleBuilderOptions<T, TProperty> RequireType<T, TProperty, TTarget>(
        IRuleBuilder<T, TProperty> rule,
        bool compatible,
        string ruleName,
        string fieldKey,
        Func<IRuleBuilder<T, TTarget>, IRuleBuilderOptions<T, TTarget>> apply) =>
        compatible
            ? (IRuleBuilderOptions<T, TProperty>)(object)apply((IRuleBuilder<T, TTarget>)(object)rule)
            : throw new InvalidOperationException($"Validation rule '{ruleName}' cannot be applied to field '{fieldKey}' of type '{typeof(TProperty).Name}'.");

    private static IRuleBuilderOptions<T, TProperty> ApplyRegex<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor,
        string fieldKey,
        bool negated,
        bool skipEmpty)
    {
        var raw = RuleArgumentValidator.ParseRequiredString(descriptor, 0, fieldKey);
        var (pattern, options) = RulePattern.ParseRegex(raw);
        return RequireString(rule, descriptor.Name, fieldKey, r =>
            negated
                ? r.SetValidator(new NotRegexValidator<T>(pattern, options, skipEmpty))
                : r.SetValidator(new RegexMatchValidator<T>(pattern, options, skipEmpty)));
    }

    private static IRuleBuilderOptions<T, TProperty> ApplyIn<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor,
        bool negated,
        bool skipEmpty)
    {
        var converted = ConvertAllowedValues<TProperty>(descriptor.Arguments);
        if (converted is not null)
        {
            return negated
                ? rule.SetValidator(new DisallowedValuesValidator<T, TProperty>(converted, EqualityComparer<TProperty>.Default, skipEmpty))
                : rule.SetValidator(new AllowedValuesValidator<T, TProperty>(converted, EqualityComparer<TProperty>.Default, skipEmpty));
        }

        var args = descriptor.Arguments.ToArray();
        return negated
            ? rule.Must(v => v is null || (skipEmpty && v is string { Length: 0 }) || !FieldAccessor.MatchesAnyValue(v, args)).WithMessage("The selected {PropertyName} is invalid.")
            : rule.Must(v => v is null || (skipEmpty && v is string { Length: 0 }) || FieldAccessor.MatchesAnyValue(v, args)).WithMessage("The selected {PropertyName} is invalid.");
    }

    private static IRuleBuilderOptions<T, TProperty> ApplyInArray<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor,
        string fieldKey,
        bool skipEmpty)
    {
        var target = RuleArgumentValidator.ParseRequiredString(descriptor, 0, fieldKey);
        var path = target.EndsWith(".*", StringComparison.Ordinal) ? target[..^2] : target;
        return rule.Must((model, value) => IsValueInArray(model, value, path, skipEmpty))
            .WithMessage("The {PropertyName} field must exist in the allowed values.");
    }

    private static bool IsValueInArray(object? model, object? value, string path, bool skipEmpty)
    {
        if (value is null || (skipEmpty && value is string { Length: 0 })) return true;
        if (!FieldAccessor.TryGetValue(model, path, out var source) || source is not IEnumerable items || source is string) return false;
        return items.Cast<object?>().Any(item => FieldAccessor.ValuesEqual(value, item));
    }

    private static IRuleBuilderOptions<T, TProperty> ApplyMatchField<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string op,
        string otherField,
        IReadOnlyDictionary<string, string> attributes,
        bool skipEmpty) =>
        rule.SetValidator(new NamedFieldComparisonValidator<T, TProperty>(op, otherField, ResolveOtherLabel(attributes, otherField), false, skipEmpty));

    private static string ResolveOtherLabel(IReadOnlyDictionary<string, string> attributes, string field) =>
        attributes.TryGetValue(field, out var attr) ? attr : field.Replace('_', ' ');

    private static IRuleBuilderOptions<T, TProperty> ApplyContains<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        IReadOnlyList<object?> expected,
        bool negated)
    {
        var snapshot = expected.ToArray();
        var message = negated
            ? "The {PropertyName} field must not contain any of the prohibited values."
            : "The {PropertyName} field is missing a required value.";
        return rule.Must(value =>
        {
            if (value is null) return true;
            if (value is not IEnumerable items || value is string) return false;
            var list = items.Cast<object?>().ToList();
            return negated
                ? !snapshot.Any(item => list.Any(actual => FieldAccessor.ValuesEqual(actual, item)))
                : snapshot.All(item => list.Any(actual => FieldAccessor.ValuesEqual(actual, item)));
        }).WithMessage(message);
    }

    private static TProperty[]? ConvertAllowedValues<TProperty>(IReadOnlyList<object?> args)
    {
        var target = Nullable.GetUnderlyingType(typeof(TProperty)) ?? typeof(TProperty);
        if (target == typeof(object))
        {
            return null;
        }

        var result = new TProperty[args.Count];
        for (var i = 0; i < args.Count; i++)
        {
            if (!TryConvertArg(args[i], target, out result[i])) return null;
        }

        return result;
    }

    private static bool TryConvertArg<TProperty>(object? arg, Type target, out TProperty converted)
    {
        if (arg is TProperty direct) { converted = direct; return true; }
        var text = arg?.ToString();
        if (text is null) { converted = default!; return false; }

        try
        {
            converted = (TProperty)ConvertText(text, target);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            converted = default!;
            return false;
        }
    }

    private static object ConvertText(string text, Type target) =>
        target == typeof(string) ? text
        : target == typeof(Guid) ? Guid.Parse(text)
        : target == typeof(Ulid) ? Ulid.Parse(text, CultureInfo.InvariantCulture)
        : target.IsEnum ? Enum.Parse(target, text, ignoreCase: true)
        : Convert.ChangeType(text, target, CultureInfo.InvariantCulture);

    private static List<(IRuleBuilderOptions<T, TProperty>, string)> ApplyIp<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        AddressFamily? family,
        string ruleName,
        string fieldKey,
        bool skipEmpty) =>
        Single(RequireString(rule, ruleName, fieldKey, s => s.SetValidator(new IpAddressValidator<T>(family, skipEmpty))), ruleName);

    private static List<(IRuleBuilderOptions<T, TProperty>, string)> ApplyDateOp<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor,
        string fieldKey,
        IReadOnlyDictionary<string, string> attributes,
        bool skipEmpty) =>
        Single(ApplyDateCompare(rule, descriptor.Name, RuleArgumentValidator.ParseRequiredString(descriptor, 0, fieldKey), attributes, skipEmpty), descriptor.Name);

    private static string? OptionalFirstArg(NamedRule descriptor) =>
        descriptor.Arguments.Count > 0 && !string.IsNullOrWhiteSpace(descriptor.Arguments[0]?.ToString())
            ? descriptor.Arguments[0]!.ToString()!.Trim()
            : null;

    private static List<(IRuleBuilderOptions<T, TProperty>, string)> Single<T, TProperty>(
        IRuleBuilderOptions<T, TProperty> builder,
        string ruleName) => [(builder, ruleName)];

    private static bool HasOption(NamedRule descriptor, string option) =>
        descriptor.Arguments.Any(a => string.Equals(a?.ToString(), option, StringComparison.OrdinalIgnoreCase));

    private static string[] StringArgs(NamedRule descriptor) =>
        [.. descriptor.Arguments.Select(static a => a?.ToString()).Where(static s => !string.IsNullOrWhiteSpace(s))!];

    private delegate List<(IRuleBuilderOptions<T, TProperty>, string)> NamedHandler<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor,
        string fieldKey,
        IReadOnlyDictionary<string, string> attributes,
        bool skipEmpty);

    private static class NamedDispatch<T, TProperty>
    {
        public static readonly Dictionary<string, NamedHandler<T, TProperty>> Handlers = new(StringComparer.Ordinal)
        {
            ["email"] = static (r, d, f, _, skip) => { var (s, a, fu, dns, spoof) = RuleOptionParser.ParseEmailModes(d, f); return ApplyEmail(r, s, a, fu, dns, spoof, f, skip); },
            ["url"] = static (r, d, f, _, skip) => Single(ApplyUrl(r, StringArgs(d), f, skip), "url"),
            ["active_url"] = static (r, _, f, _, _) => Single(RequireString(r, "active_url", f, static s => s.ActiveUrlAsync()), "active_url"),
            ["uuid"] = static (r, d, f, _, skip) => Single(ApplyUuid(r, d.Arguments.Count > 0 ? RuleArgumentValidator.ParseRequiredInt(d, 0, f, 1) : null, f, skip), "uuid"),
            ["ulid"] = static (r, _, f, _, _) => Single(RequireString(r, "ulid", f, static s => s.Ulid()), "ulid"),
            ["ip"] = static (r, _, f, _, skip) => ApplyIp(r, null, "ip", f, skip),
            ["ipv4"] = static (r, _, f, _, skip) => ApplyIp(r, AddressFamily.InterNetwork, "ipv4", f, skip),
            ["ipv6"] = static (r, _, f, _, skip) => ApplyIp(r, AddressFamily.InterNetworkV6, "ipv6", f, skip),
            ["mac_address"] = static (r, _, f, _, _) => Single(RequireString(r, "mac_address", f, static s => s.MacAddress()), "mac_address"),
            ["hex_color"] = static (r, _, f, _, _) => Single(RequireString(r, "hex_color", f, static s => s.HexColor()), "hex_color"),
            ["json"] = static (r, _, f, _, _) => Single(RequireString(r, "json", f, static s => s.Json()), "json"),
            ["timezone"] = static (r, _, f, _, _) => Single(RequireString(r, "timezone", f, static s => s.Timezone()), "timezone"),
            ["alpha"] = static (r, d, f, _, _) => Single(RequireString(r, "alpha", f, s => s.Alpha(HasOption(d, "ascii"))), "alpha"),
            ["alpha_num"] = static (r, d, f, _, _) => Single(RequireString(r, "alpha_num", f, s => s.AlphaNumeric(HasOption(d, "ascii"))), "alpha_num"),
            ["alpha_dash"] = static (r, d, f, _, _) => Single(RequireString(r, "alpha_dash", f, s => s.AlphaDash(HasOption(d, "ascii"))), "alpha_dash"),
            ["ascii"] = static (r, _, f, _, _) => Single(RequireString(r, "ascii", f, static s => s.Ascii()), "ascii"),
            ["lowercase"] = static (r, _, f, _, _) => Single(RequireString(r, "lowercase", f, static s => s.Lowercase()), "lowercase"),
            ["uppercase"] = static (r, _, f, _, _) => Single(RequireString(r, "uppercase", f, static s => s.Uppercase()), "uppercase"),
            ["starts_with"] = static (r, d, f, _, _) => Single(RequireString(r, "starts_with", f, s => s.StartsWith(StringArgs(d))), "starts_with"),
            ["doesnt_start_with"] = static (r, d, f, _, _) => Single(RequireString(r, "doesnt_start_with", f, s => s.DoesntStartWith(StringArgs(d))), "doesnt_start_with"),
            ["ends_with"] = static (r, d, f, _, _) => Single(RequireString(r, "ends_with", f, s => s.EndsWith(StringArgs(d))), "ends_with"),
            ["doesnt_end_with"] = static (r, d, f, _, _) => Single(RequireString(r, "doesnt_end_with", f, s => s.DoesntEndWith(StringArgs(d))), "doesnt_end_with"),
            ["regex"] = static (r, d, f, _, skip) => Single(ApplyRegex(r, d, f, negated: false, skip), "regex"),
            ["not_regex"] = static (r, d, f, _, skip) => Single(ApplyRegex(r, d, f, negated: true, skip), "not_regex"),
            ["in"] = static (r, d, _, _, skip) => Single(ApplyIn(r, d, negated: false, skip), "in"),
            ["not_in"] = static (r, d, _, _, skip) => Single(ApplyIn(r, d, negated: true, skip), "not_in"),
            ["in_array"] = static (r, d, f, _, skip) => Single(ApplyInArray(r, d, f, skip), "in_array"),
            ["in_array_keys"] = static (r, d, _, _, _) => Single(r.SetValidator(new DictionaryKeysValidator<T, TProperty, string>(StringArgs(d), false)), "in_array_keys"),
            ["required_array_keys"] = static (r, d, _, _, _) => Single(r.SetValidator(new DictionaryKeysValidator<T, TProperty, string>(StringArgs(d), true)), "required_array_keys"),
            ["same"] = static (r, d, f, a, skip) => Single(ApplyMatchField(r, "same", RuleArgumentValidator.ParseRequiredString(d, 0, f), a, skip), "same"),
            ["different"] = static (r, d, f, a, skip) => Single(ApplyMatchField(r, "different", RuleArgumentValidator.ParseRequiredString(d, 0, f), a, skip), "different"),
            ["confirmed"] = static (r, d, f, a, skip) => Single(ApplyMatchField(r, "confirmed", d.Arguments.Count > 0 && !string.IsNullOrWhiteSpace(d.Arguments[0]?.ToString()) ? d.Arguments[0]!.ToString()! : $"{f}_confirmation", a, skip), "confirmed"),
            ["distinct"] = static (r, d, f, _, _) => Single(ApplyDistinct(r, HasOption(d, "strict"), HasOption(d, "ignore_case"), f), "distinct"),
            ["contains"] = static (r, d, _, _, _) => Single(ApplyContains(r, d.Arguments, negated: false), "contains"),
            ["doesnt_contain"] = static (r, d, _, _, _) => Single(ApplyContains(r, d.Arguments, negated: true), "doesnt_contain"),
            ["date"] = static (r, _, f, _, skip) => Single(StructuredRuleCompiler.ApplyDate(r, f, skip), "date"),
            ["date_format"] = static (r, d, f, _, skip) => Single(RequireString(r, "date_format", f, s => s.SetValidator(new DateFormatValidator<T>(StringArgs(d), skip))), "date_format"),
            ["after"] = static (r, d, f, a, skip) => ApplyDateOp(r, d, f, a, skip),
            ["after_or_equal"] = static (r, d, f, a, skip) => ApplyDateOp(r, d, f, a, skip),
            ["before"] = static (r, d, f, a, skip) => ApplyDateOp(r, d, f, a, skip),
            ["before_or_equal"] = static (r, d, f, a, skip) => ApplyDateOp(r, d, f, a, skip),
            ["date_equals"] = static (r, d, f, a, skip) => ApplyDateOp(r, d, f, a, skip),
            ["file"] = static (r, _, f, _, _) => Single(RequireFile(r, "file", f, static s => s.UploadedFile()), "file"),
            ["image"] = static (r, d, f, _, _) => Single(RequireFile(r, "image", f, s => s.ImageFile(HasOption(d, "allow_svg"))), "image"),
            ["mimes"] = static (r, d, f, _, _) => Single(RequireFile(r, "mimes", f, s => s.Mimes(StringArgs(d))), "mimes"),
            ["mimetypes"] = static (r, d, f, _, _) => Single(RequireFile(r, "mimetypes", f, s => s.MimeTypes(StringArgs(d))), "mimetypes"),
            ["extensions"] = static (r, d, f, _, _) => Single(RequireFile(r, "extensions", f, s => s.Extensions(StringArgs(d))), "extensions"),
            ["dimensions"] = static (r, d, f, _, _) => Single(StructuredRuleCompiler.ApplyDimensions(r, RuleOptionParser.ParseDimensions(d, f), f), "dimensions"),
            ["password"] = static (r, _, f, _, skip) => StructuredRuleCompiler.ApplyPassword(r, new PasswordConstraintRule(), f, skip),
            ["exists"] = static (r, d, f, _, skip) => Single(StructuredRuleCompiler.ApplyDatabaseNamed(r, d, f, expectExists: true, skip), "exists"),
            ["unique"] = static (r, d, f, _, skip) => Single(StructuredRuleCompiler.ApplyDatabaseNamed(r, d, f, expectExists: false, skip), "unique"),
            ["current_password"] = static (r, d, _, _, skip) => Single(r.SetAsyncValidator(new CurrentPasswordRuleValidator<T, TProperty>(OptionalFirstArg(d), skip)), "current_password"),
            ["encoding"] = static (r, d, f, _, skip) => Single(r.SetAsyncValidator(new EncodingValidator<T, TProperty>(RuleArgumentValidator.ParseRequiredString(d, 0, f), skip)), "encoding"),
        };
    }
}
