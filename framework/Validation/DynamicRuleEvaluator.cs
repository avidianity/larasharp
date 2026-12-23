using FluentValidation;
using Larasharp.Framework.Validation.Rules;
using System.Collections;
using System.Globalization;

namespace Larasharp.Framework.Validation;

/// <summary>Evaluates <see cref="RuleDescriptor"/> items against dynamic dictionary fields.</summary>
internal static class DynamicRuleEvaluator
{
    private static readonly HashSet<string> StrictStringRules = new(
        "email url active_url uuid ulid ip ipv4 ipv6 mac_address hex_color json timezone alpha alpha_num alpha_dash ascii lowercase uppercase starts_with doesnt_start_with ends_with doesnt_end_with regex not_regex date_format password".Split(' '),
        StringComparer.Ordinal);

    private static readonly HashSet<string> FileOnlyRules = new(
        ["file", "image", "mimes", "mimetypes", "extensions", "dimensions"],
        StringComparer.Ordinal);

    public static bool IsExcluded(
        IReadOnlyList<RuleDescriptor> descriptors,
        IReadOnlyDictionary<string, object?> data,
        IReadOnlyList<string> wildcardKeys,
        object? rootInstance = null,
        object? itemInstance = null)
    {
        var box = new DynamicFieldBox(data, null, present: false, wildcardKeys, services: null, rootInstance, itemInstance);
        return descriptors.OfType<NamedRule>().Any(named => RuleCompiler.MatchesExclusion(named, box));
    }

    public static async Task<List<(string Path, string Message)>> EvaluateKeyedAsync(
        IReadOnlyDictionary<string, object?> data,
        string path,
        string pattern,
        bool present,
        object? value,
        IReadOnlyList<RuleDescriptor> descriptors,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        IReadOnlyList<string> wildcardKeys,
        bool stopOnFirstFailure,
        CancellationToken cancellationToken,
        bool skipDistinct = false,
        IServiceProvider? services = null,
        object? rootInstance = null,
        object? itemInstance = null)
    {
        var expanded = RuleCompiler.Expand(descriptors);
        if (RuleCompiler.HasModifier(expanded, "sometimes") && !present)
        {
            return [];
        }

        var hasBail = stopOnFirstFailure || RuleCompiler.HasModifier(expanded, "bail");
        var ctx = CreateContext(data, path, pattern, present, value, expanded, messages, attributes, wildcardKeys, stopOnFirstFailure, services, rootInstance, itemInstance);
        var errors = new List<(string Path, string Message)>();

        foreach (var descriptor in expanded)
        {
            if (ShouldSkipDescriptor(descriptor, skipDistinct)) continue;
            await EvaluateOneAsync(ctx, descriptor, errors, cancellationToken).ConfigureAwait(false);
            if (hasBail && errors.Count > 0) break;
        }

        return errors;
    }

    internal static string ResolveDisplayName(string path, string pattern, IReadOnlyDictionary<string, string> attributes) =>
        attributes.TryGetValue(path, out var direct) ? direct
        : attributes.TryGetValue(pattern, out var byPattern) ? byPattern
        : path.Replace('_', ' ');

    internal static IReadOnlyDictionary<string, string> ResolvePatternMessages(
        IReadOnlyDictionary<string, string> messages,
        string path,
        string pattern)
    {
        if (messages.Count == 0 || path == pattern)
        {
            return messages;
        }

        var copy = new Dictionary<string, string>(messages, StringComparer.Ordinal);
        foreach (var (key, val) in messages)
        {
            if (key.StartsWith(pattern + ".", StringComparison.Ordinal))
            {
                copy.TryAdd(path + key[pattern.Length..], val);
            }
        }

        return copy;
    }

    private static EvalContext CreateContext(
        IReadOnlyDictionary<string, object?> data,
        string path,
        string pattern,
        bool present,
        object? value,
        List<RuleDescriptor> expanded,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        IReadOnlyList<string> wildcardKeys,
        bool stopOnFirstFailure,
        IServiceProvider? services,
        object? rootInstance,
        object? itemInstance) =>
        new(
            data, path, pattern, ResolveDisplayName(path, pattern, attributes), present, value,
            expanded.Any(static d => d is NamedRule { Name: "required" }),
            expanded.Any(static d => d is NamedRule { Name: "numeric" or "integer" }),
            stopOnFirstFailure, messages, attributes, wildcardKeys, services, rootInstance, itemInstance);

    private static bool ShouldSkipDescriptor(RuleDescriptor descriptor, bool skipDistinct) =>
        RuleCompiler.IsModifier(descriptor) || (skipDistinct && descriptor is DistinctRule or NamedRule { Name: "distinct" });

    private static async Task EvaluateOneAsync(
        EvalContext ctx,
        RuleDescriptor descriptor,
        List<(string Path, string Message)> errors,
        CancellationToken cancellationToken)
    {
        if (TryEvaluatePresence(ctx, descriptor, errors)) return;
        if (ShouldSkipNullOrEmpty(ctx, descriptor)) return;

        if (await TryEvaluateCompositeAsync(ctx, descriptor, errors, cancellationToken).ConfigureAwait(false))
            return;

        if (TryGetTypeMismatchMessage(ctx, descriptor) is { } mismatch)
        {
            errors.Add((ctx.Path, mismatch));
            return;
        }

        await EvaluateBoxAsync(ctx, descriptor, errors, cancellationToken).ConfigureAwait(false);
    }

    private static bool TryEvaluatePresence(EvalContext ctx, RuleDescriptor descriptor, List<(string Path, string Message)> errors)
    {
        if (descriptor is not NamedRule named
            || !DynamicPresenceEvaluator.TryEvaluate(
                named, ctx.Present, ctx.Value, ctx.Path, ctx.Pattern, ctx.DisplayName,
                ctx.Data, ctx.WildcardKeys, ctx.Messages, ctx.Attributes,
                ctx.RootInstance, ctx.ItemInstance, out var presenceError))
        {
            return false;
        }

        if (presenceError is not null) errors.Add((ctx.Path, presenceError));
        return true;
    }

    private static bool ShouldSkipNullOrEmpty(EvalContext ctx, RuleDescriptor descriptor)
    {
        var isImplicit = RuleCompiler.IsImplicit(descriptor.Name);
        if (ctx.Value is null && !isImplicit) return true;
        return !ctx.HasRequired && !isImplicit && ctx.Value is string empty && empty.Length == 0;
    }

    private static async Task<bool> TryEvaluateCompositeAsync(
        EvalContext ctx,
        RuleDescriptor descriptor,
        List<(string Path, string Message)> errors,
        CancellationToken cancellationToken)
    {
        if (descriptor is CustomRule custom)
        {
            await custom.EvaluateAsync(ctx.DisplayName, ctx.Value, msg => errors.Add((ctx.Path, msg)), cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (descriptor is AnyOfRule anyOf)
        {
            await EvaluateAnyOfAsync(ctx, anyOf, errors, cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (descriptor is ForEachRule forEach)
        {
            await EvaluateForEachAsync(ctx, forEach, errors, cancellationToken).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    private static string? TryGetTypeMismatchMessage(EvalContext ctx, RuleDescriptor descriptor)
    {
        if (ctx.Value is null) return null;
        var fallback = GetMismatchFallback(ctx.Value, ctx.DisplayName, descriptor);
        return fallback is null ? null : ResolveCustomOrDefault(ctx, descriptor, fallback);
    }

    private static string? GetMismatchFallback(object value, string displayName, RuleDescriptor descriptor)
    {
        if (IsStrictStringRule(descriptor) && value is not string) return $"The {displayName} field must be a string.";
        if (IsDateRule(descriptor) && !IsDateLikeValue(value)) return $"The {displayName} field must be a valid date.";
        if (IsFileOnlyRule(descriptor) && value is not IFormFile) return $"The {displayName} field must be a file.";
        return IsInvalidDistinctTarget(value, descriptor) ? $"The {displayName} field must be an array." : null;
    }

    private static bool IsInvalidDistinctTarget(object value, RuleDescriptor descriptor) =>
        descriptor is DistinctRule or NamedRule { Name: "distinct" } && (value is not IEnumerable || value is string);

    private static bool IsDateLikeValue(object value) =>
        value is string or DateTime or DateTimeOffset or DateOnly;

    private static string ResolveCustomOrDefault(EvalContext ctx, RuleDescriptor descriptor, string fallback)
    {
        var merged = ResolvePatternMessages(ctx.Messages, ctx.Path, ctx.Pattern);
        var resolved = RuleMessageFormatter.Resolve(merged, ctx.Attributes, ctx.Path, ctx.Pattern, descriptor.Name, descriptor);
        return resolved is null ? fallback : resolved.Replace("{PropertyName}", ctx.DisplayName, StringComparison.Ordinal);
    }

    private static async Task EvaluateBoxAsync(
        EvalContext ctx,
        RuleDescriptor descriptor,
        List<(string Path, string Message)> errors,
        CancellationToken cancellationToken)
    {
        var box = new DynamicFieldBox(ctx.Data, ctx.Value, ctx.Present, ctx.WildcardKeys, ctx.Services, ctx.RootInstance, ctx.ItemInstance);
        var validator = DynamicFieldBox.BuildValidator(
            descriptor, ctx.Value, ctx.Path, ctx.Pattern, ctx.DisplayName, ctx.TreatAsNumeric, ctx.Messages, ctx.Attributes);
        var vctx = new ValidationContext<DynamicFieldBox>(box);
        if (errors.Count > 0)
        {
            ValidationSetup.MarkAnyFieldFailed(vctx);
        }

        var result = await validator.ValidateAsync(vctx, cancellationToken).ConfigureAwait(false);
        foreach (var failure in result.Errors)
        {
            errors.Add((ctx.Path, failure.ErrorMessage));
        }
    }

    private static async Task EvaluateAnyOfAsync(
        EvalContext ctx,
        AnyOfRule anyOf,
        List<(string Path, string Message)> errors,
        CancellationToken cancellationToken)
    {
        List<(string Path, string Message)>? firstBranchErrors = null;
        foreach (var branch in anyOf.Branches)
        {
            var branchErrors = await EvaluateKeyedAsync(
                ctx.Data, ctx.Path, ctx.Pattern, ctx.Present, ctx.Value, branch,
                ctx.Messages, ctx.Attributes, ctx.WildcardKeys, stopOnFirstFailure: false,
                cancellationToken, services: ctx.Services,
                rootInstance: ctx.RootInstance, itemInstance: ctx.ItemInstance).ConfigureAwait(false);
            if (branchErrors.Count == 0) return;
            firstBranchErrors ??= branchErrors;
        }

        if (firstBranchErrors is not null) errors.AddRange(firstBranchErrors);
    }

    private static async Task EvaluateForEachAsync(
        EvalContext ctx,
        ForEachRule forEach,
        List<(string Path, string Message)> errors,
        CancellationToken cancellationToken)
    {
        if (ctx.Value is null) return;
        if (ctx.Value is not IEnumerable items || ctx.Value is string)
        {
            errors.Add((ctx.Path, $"The {ctx.DisplayName} field must be an array."));
            return;
        }

        var expanded = RuleCompiler.Expand(forEach.ItemRules);
        var index = 0;
        foreach (var item in items)
        {
            var key = index.ToString(CultureInfo.InvariantCulture);
            var itemKeys = ctx.WildcardKeys.Concat([key]).ToArray();
            if (!IsExcluded(expanded, ctx.Data, itemKeys, ctx.RootInstance, itemInstance: item))
            {
                var itemErrors = await EvaluateKeyedAsync(
                    ctx.Data, $"{ctx.Path}.{index}", $"{ctx.Pattern}.*", present: true, item, expanded,
                    ctx.Messages, ctx.Attributes, itemKeys, ctx.StopOnFirstFailure, cancellationToken,
                    services: ctx.Services, rootInstance: ctx.RootInstance, itemInstance: item).ConfigureAwait(false);
                errors.AddRange(itemErrors);
                if (ctx.StopOnFirstFailure && itemErrors.Count > 0)
                {
                    break;
                }
            }

            index++;
        }
    }

    internal static bool IsStrictStringRule(RuleDescriptor descriptor) =>
        descriptor is EmailRule or UrlRule or UuidRule or PasswordConstraintRule
        || (descriptor is NamedRule named && StrictStringRules.Contains(named.Name));

    internal static bool IsDateRule(RuleDescriptor descriptor) =>
        descriptor is DateConstraintRule or NamedRule { Name: "date" };

    internal static bool IsFileOnlyRule(RuleDescriptor descriptor) =>
        descriptor is FileRule or DimensionsRule
        || (descriptor is NamedRule named && FileOnlyRules.Contains(named.Name));

    internal interface IBranchContext
    {
        object? Parent { get; }

        string PropertyPath { get; }
    }

    internal interface IDynamicFieldBox
    {
        IReadOnlyDictionary<string, object?> Data { get; }

        IReadOnlyList<string> WildcardKeys { get; }

        IServiceProvider? Services { get; }

        object? RootInstance { get; }

        object? ItemInstance { get; }
    }

    private sealed record EvalContext(
        IReadOnlyDictionary<string, object?> Data,
        string Path,
        string Pattern,
        string DisplayName,
        bool Present,
        object? Value,
        bool HasRequired,
        bool TreatAsNumeric,
        bool StopOnFirstFailure,
        IReadOnlyDictionary<string, string> Messages,
        IReadOnlyDictionary<string, string> Attributes,
        IReadOnlyList<string> WildcardKeys,
        IServiceProvider? Services,
        object? RootInstance,
        object? ItemInstance);
}
