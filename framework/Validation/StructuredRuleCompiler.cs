using FluentValidation;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation.Rules;
using Larasharp.Framework.Validation.Validators;

namespace Larasharp.Framework.Validation;

/// <summary>Compiles structured <see cref="RuleDescriptor"/> subclasses (file, image, dimensions, date, password, enum, any_of, for_each).</summary>
internal static class StructuredRuleCompiler
{
    public static List<(IRuleBuilderOptions<T, TProperty> Builder, string RuleName)>? TryApply<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        RuleDescriptor descriptor,
        string fieldKey,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        bool skipEmpty,
        Type? modelType = null,
        bool stopOnFirstFailure = false,
        Func<T, bool>? ulidActive = null) =>
        TryApplySimple(rule, descriptor, fieldKey, skipEmpty, ulidActive)
        ?? TryApplyComposite(rule, descriptor, fieldKey, messages, attributes, skipEmpty, modelType, stopOnFirstFailure);

    private static List<(IRuleBuilderOptions<T, TProperty> Builder, string RuleName)>? TryApplySimple<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        RuleDescriptor descriptor,
        string fieldKey,
        bool skipEmpty,
        Func<T, bool>? ulidActive) =>
        descriptor switch
        {
            EmailRule email => FormatRuleCompiler.ApplyEmail(rule, email.StrictMode, email.FilterMode, email.FilterUnicodeMode, email.ValidateMx, email.SpoofCheck, fieldKey, skipEmpty),
            UrlRule url => [(FormatRuleCompiler.ApplyUrl(rule, [.. url.AllowedProtocols], fieldKey, skipEmpty), "url")],
            UuidRule uuid => [(FormatRuleCompiler.ApplyUuid(rule, uuid.RequiredVersion, fieldKey, skipEmpty), "uuid")],
            DistinctRule distinct => [(FormatRuleCompiler.ApplyDistinct(rule, distinct.StrictMode, distinct.CaseInsensitive, fieldKey), "distinct")],
            EnumRuleBase enumRule => [(rule.SetValidator(new EnumAllowedValuesValidator<T, TProperty>(enumRule, skipEmpty)), "enum")],
            ExistsRule exists => [(ApplyDatabaseRule(rule, exists.Table, exists.Column, exists.Clauses, exists.ConnectionName, expectExists: true, ignoreValue: null, ignoreColumn: null, fieldKey, skipEmpty, ulidActive), "exists")],
            UniqueRule unique => [(ApplyDatabaseRule(rule, unique.Table, unique.Column, unique.Clauses, unique.ConnectionName, expectExists: false, unique.IgnoredId, unique.IgnoredId is null ? null : unique.IgnoredIdColumn, fieldKey, skipEmpty, ulidActive), "unique")],
            _ => null,
        };

    private static List<(IRuleBuilderOptions<T, TProperty> Builder, string RuleName)>? TryApplyComposite<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        RuleDescriptor descriptor,
        string fieldKey,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        bool skipEmpty,
        Type? modelType,
        bool stopOnFirstFailure) =>
        descriptor switch
        {
            DateConstraintRule dateRule => ApplyDateConstraint(rule, dateRule, fieldKey, attributes, skipEmpty),
            FileRule fileRule => ApplyFileRule(rule, fileRule, fieldKey),
            DimensionsRule dims => [(ApplyDimensions(rule, dims, fieldKey), "dimensions")],
            PasswordConstraintRule pwd => ApplyPassword(rule, pwd, fieldKey, skipEmpty),
            AnyOfRule anyOf => [(rule.SetAsyncValidator(new AnyOfRuleValidator<T, TProperty>(anyOf, fieldKey, messages, attributes, modelType)), "any_of")],
            ForEachRule forEach => [(rule.SetAsyncValidator(new ForEachRuleValidator<T, TProperty>(forEach, fieldKey, messages, attributes, modelType, stopOnFirstFailure)), "for_each")],
            _ => null,
        };

    public static IRuleBuilderOptions<T, TProperty> ApplyDate<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string fieldKey,
        bool skipEmpty)
    {
        if (typeof(TProperty) == typeof(string))
            return FormatRuleCompiler.RequireString(rule, "date", fieldKey, static s => s.ValidDate());

        var underlying = Nullable.GetUnderlyingType(typeof(TProperty)) ?? typeof(TProperty);
        if (underlying == typeof(DateOnly) || underlying == typeof(DateTime) || underlying == typeof(DateTimeOffset))
            return rule.Must(static _ => true);

        if (typeof(TProperty) == typeof(object))
        {
            return rule.Must(v => v is null || (skipEmpty && v is string { Length: 0 }) || RulePattern.TryParseDate(v, out _))
                .WithMessage("The {PropertyName} field must be a valid date.");
        }

        throw new InvalidOperationException($"Validation rule 'date' cannot be applied to field '{fieldKey}' of type '{typeof(TProperty).Name}'.");
    }

    public static IRuleBuilderOptions<T, TProperty> ApplyDimensions<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        DimensionsRule dims,
        string fieldKey)
    {
        var snap = SnapshotDimensions(dims);
        return FormatRuleCompiler.RequireFile(rule, "dimensions", fieldKey, r => r.ImageDimensions(d => CopyDimensions(snap, d)));
    }

    public static List<(IRuleBuilderOptions<T, TProperty> Builder, string RuleName)> ApplyPassword<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        PasswordConstraintRule pwd,
        string fieldKey,
        bool skipEmpty)
    {
        var min = pwd.MinLength;
        var letters = pwd.RequireLetters;
        var mixed = pwd.RequireMixedCase;
        var numbers = pwd.RequireNumbers;
        var symbols = pwd.RequireSymbols;
        var baseRule = FormatRuleCompiler.RequireString(rule, "password", fieldKey, r => r.Password(p =>
        {
            if (min.HasValue) p.Min(min.Value);
            if (letters) p.Letters();
            if (mixed) p.MixedCase();
            if (numbers) p.Numbers();
            if (symbols) p.Symbols();
        }));
        if (pwd.UncompromisedThreshold is not { } threshold)
        {
            return [(baseRule, "password")];
        }

        var uncompromised = FormatRuleCompiler.RequireString(rule, "password", fieldKey,
            r => r.SetAsyncValidator(new PasswordUncompromisedValidator<T>(threshold, skipEmpty)));
        return [(baseRule, "password"), (uncompromised, "password")];
    }

    public static IRuleBuilderOptions<T, TProperty> ApplyDatabaseNamed<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor,
        string fieldKey,
        bool expectExists,
        bool skipEmpty,
        Func<T, bool>? ulidActive = null)
    {
        var (table, column, ignoreValue, ignoreColumn, clauses) = RuleOptionParser.ParseDatabaseRule(descriptor, fieldKey, isUnique: !expectExists);
        return rule.SetAsyncValidator(new DatabaseExistenceValidator<T, TProperty>(
            table, column, expectExists, ignoreValue, ignoreColumn, clauses, connectionName: null, skipEmpty, ulidActive));
    }

    private static IRuleBuilderOptions<T, TProperty> ApplyDatabaseRule<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        string table,
        string? column,
        IReadOnlyList<QueryClause> rawClauses,
        string? connectionName,
        bool expectExists,
        object? ignoreValue,
        string? ignoreColumn,
        string fieldKey,
        bool skipEmpty,
        Func<T, bool>? ulidActive)
    {
        var resolvedColumn = column ?? RuleOptionParser.DefaultColumnName(fieldKey);
        var clauses = rawClauses.Select(ConvertClause).ToArray();
        return rule.SetAsyncValidator(new DatabaseExistenceValidator<T, TProperty>(
            table, resolvedColumn, expectExists, ignoreValue, ignoreColumn, clauses, connectionName, skipEmpty, ulidActive));
    }

    private static DatabaseRuleClause ConvertClause(QueryClause clause) =>
        clause.Operator switch
        {
            "=" => clause.Value is null
                ? new DatabaseRuleClause(DatabaseRuleClauseKind.IsNull, clause.Column)
                : new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, clause.Column, clause.Value),
            "!=" => clause.Value is null
                ? new DatabaseRuleClause(DatabaseRuleClauseKind.IsNotNull, clause.Column)
                : new DatabaseRuleClause(DatabaseRuleClauseKind.NotEquals, clause.Column, clause.Value),
            "IS NULL" => new DatabaseRuleClause(DatabaseRuleClauseKind.IsNull, clause.Column),
            "IS NOT NULL" => new DatabaseRuleClause(DatabaseRuleClauseKind.IsNotNull, clause.Column),
            _ => throw new InvalidOperationException($"Unsupported database rule clause operator '{clause.Operator}'."),
        };

    private static List<(IRuleBuilderOptions<T, TProperty>, string)> ApplyDateConstraint<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        DateConstraintRule dateRule,
        string fieldKey,
        IReadOnlyDictionary<string, string> attributes,
        bool skipEmpty)
    {
        var emitted = new List<(IRuleBuilderOptions<T, TProperty>, string)>();
        var formats = dateRule.Formats.ToArray();
        var constraints = dateRule.Constraints.ToArray();

        emitted.Add((ApplyDate(rule, fieldKey, skipEmpty), "date"));
        if (formats.Length > 0)
        {
            emitted.Add((FormatRuleCompiler.RequireString(rule, "date_format", fieldKey, r => r.SetValidator(new DateFormatValidator<T>(formats, skipEmpty))), "date_format"));
        }

        foreach (var constraint in constraints)
        {
            emitted.Add((FormatRuleCompiler.ApplyDateCompare(rule, constraint.Operator, constraint.Target, attributes, skipEmpty), constraint.Operator));
        }

        return emitted;
    }

    private static List<(IRuleBuilderOptions<T, TProperty>, string)> ApplyFileRule<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        FileRule fileRule,
        string fieldKey)
    {
        if (!typeof(IFormFile).IsAssignableFrom(typeof(TProperty)))
        {
            throw new InvalidOperationException($"Validation rule '{fileRule.Name}' cannot be applied to field '{fieldKey}' of type '{typeof(TProperty).Name}'.");
        }

        var file = (IRuleBuilder<T, IFormFile?>)(object)rule;
        var emitted = new List<(IRuleBuilderOptions<T, TProperty>, string)>();
        var extensions = fileRule.AllowedExtensions.ToArray();
        var types = fileRule.AllowedTypes.ToArray();
        var dims = fileRule.ImageDimensions;

        emitted.Add(((IRuleBuilderOptions<T, TProperty>)(object)(fileRule is ImageRule img ? file.ImageFile(img.AllowSvg) : file.UploadedFile()), fileRule.Name));
        if (fileRule.MinBytes is { } minB) emitted.Add(((IRuleBuilderOptions<T, TProperty>)(object)file.MinFileSize(minB), "min"));
        if (fileRule.MaxBytes is { } maxB) emitted.Add(((IRuleBuilderOptions<T, TProperty>)(object)file.MaxFileSize(maxB), "max"));
        if (fileRule.ExactBytes is { } exactB) emitted.Add(((IRuleBuilderOptions<T, TProperty>)(object)file.ExactFileSize(exactB), "size"));
        if (extensions.Length > 0) emitted.Add(((IRuleBuilderOptions<T, TProperty>)(object)file.Extensions(extensions), "extensions"));
        if (types.Length > 0) emitted.Add(((IRuleBuilderOptions<T, TProperty>)(object)ApplyFileTypes(file, types), "mimes"));
        if (dims is not null)
        {
            var snap = SnapshotDimensions(dims);
            emitted.Add(((IRuleBuilderOptions<T, TProperty>)(object)file.ImageDimensions(d => CopyDimensions(snap, d)), "dimensions"));
        }

        if (fileRule.RequiredEncoding is { } encoding)
        {
            emitted.Add(((IRuleBuilderOptions<T, TProperty>)(object)file.SetAsyncValidator(new EncodingValidator<T, IFormFile?>(encoding, skipEmpty: false)), "encoding"));
        }

        return emitted;
    }

    private static IRuleBuilderOptions<T, IFormFile?> ApplyFileTypes<T>(IRuleBuilder<T, IFormFile?> file, string[] types) =>
        types.Any(static t => t.Contains('/', StringComparison.Ordinal))
            ? file.MimeTypes(types)
            : file.Mimes(types);

    private static DimensionsRule SnapshotDimensions(DimensionsRule source)
    {
        var copy = new DimensionsRule();
        if (source.ExactWidth is { } w) copy.Width(w);
        if (source.ExactHeight is { } h) copy.Height(h);
        if (source.MinimumWidth is { } minW) copy.MinWidth(minW);
        if (source.MaximumWidth is { } maxW) copy.MaxWidth(maxW);
        if (source.MinimumHeight is { } minH) copy.MinHeight(minH);
        if (source.MaximumHeight is { } maxH) copy.MaxHeight(maxH);
        if (source.AspectRatio is { } ratio) copy.Ratio(ratio);
        return copy;
    }

    private static void CopyDimensions(DimensionsRule source, ImageDimensionsRule target)
    {
        if (source.ExactWidth is { } w) target.Width(w);
        if (source.ExactHeight is { } h) target.Height(h);
        if (source.MinimumWidth is { } minW) target.MinWidth(minW);
        if (source.MaximumWidth is { } maxW) target.MaxWidth(maxW);
        if (source.MinimumHeight is { } minH) target.MinHeight(minH);
        if (source.MaximumHeight is { } maxH) target.MaxHeight(maxH);
        if (source.AspectRatio is { } ratio) target.Ratio(ratio);
    }
}
