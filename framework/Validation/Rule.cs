using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation.Rules;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Validation;

/// <summary>Laravel 13 universal <c>Rule.*</c> static factory producing structured validation rules.</summary>
public static class Rule
{
    public static RuleDescriptor Bail() => Flag("bail");
    public static RuleDescriptor ExcludeIf(string field, params object?[] values) => FieldValues("exclude_if", field, values);
    public static RuleDescriptor Nullable() => Flag("nullable");
    public static RuleDescriptor ExcludeWith(string field) => Single("exclude_with", field);
    public static RuleDescriptor Sometimes() => Flag("sometimes");
    public static RuleDescriptor ExcludeUnless(string field, params object?[] values) => FieldValues("exclude_unless", field, values);
    public static RuleDescriptor Exclude() => Flag("exclude");
    public static RuleDescriptor ExcludeWithout(string field) => Single("exclude_without", field);

    public static WhenRule When(bool condition, RuleSpec rules, RuleSpec? otherwise = null) =>
        new(() => condition, (rules ?? throw new ArgumentNullException(nameof(rules))).Rules, otherwise?.Rules, staticCondition: condition);

    public static WhenRule When(Func<bool> condition, RuleSpec rules, RuleSpec? otherwise = null) =>
        new(condition, (rules ?? throw new ArgumentNullException(nameof(rules))).Rules, otherwise?.Rules);

    public static AnyOfRule AnyOf(params RuleSpec[] branches)
    {
        ArgumentNullException.ThrowIfNull(branches);
        return new AnyOfRule([.. branches.Where(static b => b is not null).Select(static b => b.Rules)]);
    }

    public static ForEachRule ForEach(RuleSpec rules) => new((rules ?? throw new ArgumentNullException(nameof(rules))).Rules);

    public static RuleDescriptor Required() => Flag("required");
    public static RuleDescriptor RequiredIf(string field, params object?[] values) => FieldValues("required_if", field, values);
    public static RuleDescriptor RequiredWith(params string[] fields) => Fields("required_with", fields);
    public static RuleDescriptor RequiredIfAccepted(string field) => Single("required_if_accepted", field);
    public static RuleDescriptor RequiredUnless(string field, params object?[] values) => FieldValues("required_unless", field, values);
    public static RuleDescriptor RequiredWithAll(params string[] fields) => Fields("required_with_all", fields);
    public static RuleDescriptor RequiredIfDeclined(string field) => Single("required_if_declined", field);
    public static RuleDescriptor RequiredWithout(params string[] fields) => Fields("required_without", fields);
    public static RuleDescriptor Filled() => Flag("filled");
    public static RuleDescriptor RequiredWithoutAll(params string[] fields) => Fields("required_without_all", fields);

    public static RuleDescriptor Present() => Flag("present");
    public static RuleDescriptor PresentIf(string field, params object?[] values) => FieldValues("present_if", field, values);
    public static RuleDescriptor PresentWith(params string[] fields) => Fields("present_with", fields);
    public static RuleDescriptor PresentUnless(string field, params object?[] values) => FieldValues("present_unless", field, values);
    public static RuleDescriptor PresentWithAll(params string[] fields) => Fields("present_with_all", fields);

    public static RuleDescriptor Missing() => Flag("missing");
    public static RuleDescriptor MissingIf(string field, params object?[] values) => FieldValues("missing_if", field, values);
    public static RuleDescriptor MissingWith(params string[] fields) => Fields("missing_with", fields);
    public static RuleDescriptor MissingUnless(string field, params object?[] values) => FieldValues("missing_unless", field, values);
    public static RuleDescriptor MissingWithAll(params string[] fields) => Fields("missing_with_all", fields);

    public static RuleDescriptor Prohibited() => Flag("prohibited");
    public static RuleDescriptor ProhibitedIf(string field, params object?[] values) => FieldValues("prohibited_if", field, values);
    public static RuleDescriptor ProhibitedIfAccepted(string field) => Single("prohibited_if_accepted", field);
    public static RuleDescriptor ProhibitedUnless(string field, params object?[] values) => FieldValues("prohibited_unless", field, values);
    public static RuleDescriptor ProhibitedIfDeclined(string field) => Single("prohibited_if_declined", field);
    public static RuleDescriptor Prohibits(params string[] fields) => Fields("prohibits", fields);

    public static RuleDescriptor Accepted() => Flag("accepted");
    public static RuleDescriptor AcceptedIf(string field, params object?[] values) => FieldValues("accepted_if", field, values);
    public static RuleDescriptor Declined() => Flag("declined");
    public static RuleDescriptor DeclinedIf(string field, params object?[] values) => FieldValues("declined_if", field, values);
    public static RuleDescriptor Boolean(bool strict = false) => strict ? new NamedRule("boolean", "strict") : Flag("boolean");
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches Laravel 13 Rule.String API.")]
    public static RuleDescriptor String() => Flag("string");
    public static RuleDescriptor Array(params string[] allowedKeys) => new NamedRule("array", [.. (allowedKeys ?? []).Cast<object?>()]);
    public static RuleDescriptor Numeric() => Flag("numeric");
    public static RuleDescriptor Same(string field) => Single("same", field);
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches Laravel 13 Rule.Integer API.")]
    public static RuleDescriptor Integer() => Flag("integer");
    public static RuleDescriptor Different(string field) => Single("different", field);
    public static RuleDescriptor List() => Flag("list");
    public static RuleDescriptor Confirmed(string? confirmationField = null) =>
        string.IsNullOrWhiteSpace(confirmationField) ? Flag("confirmed") : new NamedRule("confirmed", confirmationField);
    public static RuleDescriptor In(params object?[] values) => new NamedRule("in", values ?? []);
    public static RuleDescriptor InArray(string field) => Single("in_array", field);
    public static RuleDescriptor NotIn(params object?[] values) => new NamedRule("not_in", values ?? []);
    public static RuleDescriptor InArrayKeys(params string[] keys) => Fields("in_array_keys", keys);
    public static EnumRule<TEnum> Enum<TEnum>() where TEnum : struct, Enum => new();
    public static RuleDescriptor RequiredArrayKeys(params string[] keys) => Fields("required_array_keys", keys);

    public static RuleDescriptor Min(decimal value) => new NamedRule("min", value);
    public static RuleDescriptor Gt(string field) => Single("gt", field);
    public static RuleDescriptor Max(decimal value) => new NamedRule("max", value);
    public static RuleDescriptor Gte(string field) => Single("gte", field);
    public static RuleDescriptor Size(decimal value) => new NamedRule("size", value);
    public static RuleDescriptor Lt(string field) => Single("lt", field);
    public static RuleDescriptor Between(decimal min, decimal max) => new NamedRule("between", min, max);
    public static RuleDescriptor Lte(string field) => Single("lte", field);
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches Laravel 13 Rule.Decimal API.")]
    public static RuleDescriptor Decimal(int min, int? max = null) =>
        max.HasValue ? new NamedRule("decimal", min, max.Value) : new NamedRule("decimal", min);
    public static RuleDescriptor Digits(int length) => new NamedRule("digits", length);
    public static RuleDescriptor DigitsBetween(int min, int max) => new NamedRule("digits_between", min, max);
    public static RuleDescriptor MinDigits(int min) => new NamedRule("min_digits", min);
    public static RuleDescriptor MultipleOf(decimal factor) => new NamedRule("multiple_of", factor);
    public static RuleDescriptor MaxDigits(int max) => new NamedRule("max_digits", max);

    public static EmailRule Email() => new();
    public static UrlRule Url() => new();
    public static RuleDescriptor ActiveUrl() => Flag("active_url");
    public static UuidRule Uuid() => new();
    public static RuleDescriptor Ulid() => Flag("ulid");
    public static RuleDescriptor StartsWith(params string[] values) => Fields("starts_with", values);
    public static RuleDescriptor Ip() => Flag("ip");
    public static RuleDescriptor Regex(string pattern) => Single("regex", pattern);
    public static RuleDescriptor Ipv4() => Flag("ipv4");
    public static RuleDescriptor DoesntStartWith(params string[] values) => Fields("doesnt_start_with", values);
    public static RuleDescriptor Ipv6() => Flag("ipv6");
    public static RuleDescriptor NotRegex(string pattern) => Single("not_regex", pattern);
    public static RuleDescriptor MacAddress() => Flag("mac_address");
    public static RuleDescriptor EndsWith(params string[] values) => Fields("ends_with", values);
    public static RuleDescriptor HexColor() => Flag("hex_color");
    public static RuleDescriptor Encoding(string encoding) => Single("encoding", encoding);
    public static RuleDescriptor Json() => Flag("json");
    public static RuleDescriptor DoesntEndWith(params string[] values) => Fields("doesnt_end_with", values);
    public static RuleDescriptor Timezone() => Flag("timezone");
    public static RuleDescriptor Alpha(bool ascii = false) => AsciiOption("alpha", ascii);
    public static RuleDescriptor Ascii() => Flag("ascii");
    public static RuleDescriptor AlphaNum(bool ascii = false) => AsciiOption("alpha_num", ascii);
    public static RuleDescriptor Lowercase() => Flag("lowercase");
    public static RuleDescriptor AlphaDash(bool ascii = false) => AsciiOption("alpha_dash", ascii);
    public static RuleDescriptor Uppercase() => Flag("uppercase");

    public static DistinctRule Distinct() => new();
    public static RuleDescriptor Contains(params object?[] values) => new NamedRule("contains", values ?? []);
    public static RuleDescriptor DoesntContain(params object?[] values) => new NamedRule("doesnt_contain", values ?? []);

    public static DateConstraintRule Date() => new();
    public static RuleDescriptor DateFormat(params string[] formats) => Fields("date_format", formats);
    public static RuleDescriptor DateEquals(string date) => Single("date_equals", date);
    public static FileRule File() => new();
    public static RuleDescriptor After(string date) => Single("after", date);
    public static ImageRule Image() => new();
    public static RuleDescriptor AfterOrEqual(string date) => Single("after_or_equal", date);
    public static DimensionsRule Dimensions() => new();
    public static RuleDescriptor Before(string date) => Single("before", date);
    public static PasswordConstraintRule Password() => new();
    public static RuleDescriptor BeforeOrEqual(string date) => Single("before_or_equal", date);

    public static RuleDescriptor CurrentPassword(string? guard = null) =>
        string.IsNullOrWhiteSpace(guard) ? Flag("current_password") : new NamedRule("current_password", guard);

    public static ExistsRule Exists(string table, string? column = null) => new(table, column);
    public static UniqueRule Unique(string table, string? column = null) => new(table, column);

    public static CustomRule Custom(ICustomRule rule) => new(rule);
    public static CustomRule Custom(Action<string, object?, Action<string>> callback) => new(callback);
    public static CustomRule CustomAsync(Func<string, object?, Action<string>, CancellationToken, ValueTask> callback) => new(callback);

    private static NamedRule Flag(string name) => new(name);

    private static NamedRule AsciiOption(string name, bool ascii) =>
        ascii ? new NamedRule(name, "ascii") : new NamedRule(name);

    private static NamedRule Single(string name, string argument)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument);
        return new NamedRule(name, argument);
    }

    private static NamedRule FieldValues(string name, string field, object?[] values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentNullException.ThrowIfNull(values);
        var args = new object?[values.Length + 1];
        args[0] = field;
        System.Array.Copy(values, 0, args, 1, values.Length);
        return new NamedRule(name, args);
    }

    private static NamedRule Fields(string name, string[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new NamedRule(name, [.. values.Cast<object?>()]);
    }
}
