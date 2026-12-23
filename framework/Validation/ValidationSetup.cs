using Larasharp.Framework.Http;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using FluentValidation.Resources;

namespace Larasharp.Framework.Validation;

/// <summary>
/// Global FluentValidation settings: snake_case field keys, Laravel-style field names,
/// and messages from <c>lang/en/http-validation.json</c> with no fallback.
/// </summary>
internal static class ValidationSetup
{
    private static readonly Lock Gate = new();
    private static readonly AsyncLocal<MessageCatalog?> Scoped = new();
    private static readonly AsyncLocal<IServiceProvider?> ScopedServices = new();
    private const string FailedFieldsKey = "__larasharp_failed_fields";
    private const string AnyFailedKey = "__larasharp_any_failed";
    private static MessageLanguage? language;

    public static IServiceProvider? CurrentServices => ScopedServices.Value;

    public static void Apply(MessageCatalog messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        lock (Gate)
        {
            if (language is not null)
            {
                language.Update(messages);
                return;
            }

            language = new MessageLanguage(messages);
            ValidatorOptions.Global.LanguageManager = language;
            ValidatorOptions.Global.PropertyNameResolver = (_, member, expression) => FieldName(member, expression);
            ValidatorOptions.Global.DisplayNameResolver = (_, member, expression) =>
                FieldName(member, expression)?.Replace('_', ' ');
        }
    }

    public static IDisposable UseCatalog(MessageCatalog messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var previous = Scoped.Value;
        Scoped.Value = messages;
        return new CatalogScope(previous);
    }

    public static IDisposable UseServices(IServiceProvider? services)
    {
        var previous = ScopedServices.Value;
        ScopedServices.Value = services;
        return new ServiceScope(previous);
    }

    public static TService? ResolveService<TService>(object? instance)
        where TService : class
    {
        var provider = ScopedServices.Value
            ?? (instance is DynamicRuleEvaluator.IDynamicFieldBox box ? box.Services : null);
        return provider?.GetService(typeof(TService)) as TService;
    }

    public static void MarkFieldFailed(IValidationContext context, string propertyPath)
    {
        if (!context.RootContextData.TryGetValue(FailedFieldsKey, out var existing) || existing is not HashSet<string> set)
        {
            set = new HashSet<string>(StringComparer.Ordinal);
            context.RootContextData[FailedFieldsKey] = set;
        }

        set.Add(propertyPath);
    }

    public static void MarkAnyFieldFailed(IValidationContext context) =>
        context.RootContextData[AnyFailedKey] = true;

    public static bool HasFieldFailed(IValidationContext context, string propertyPath) =>
        (context.RootContextData.TryGetValue(AnyFailedKey, out var any) && any is true)
        || (context.RootContextData.TryGetValue(FailedFieldsKey, out var existing)
            && existing is HashSet<string> set
            && set.Contains(propertyPath));

    /// <summary>Returns the JSON property name for a member, honoring <see cref="JsonPropertyNameAttribute"/> before snake_case conversion.</summary>
    public static string MemberJsonName(MemberInfo member) =>
        member.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
        ?? JsonNamingPolicy.SnakeCaseLower.ConvertName(member.Name);

    /// <summary>Returns the JSON path of a rule's member, skipping the <c>Value</c> of an <see cref="PatchField{T}"/> or <see cref="Nullable{T}"/>.</summary>
    public static string? FieldName(MemberInfo? member, LambdaExpression? expression)
    {
        var names = new List<string>();
        var current = member is not null ? UnwrapMember(expression?.Body) : expression?.Body as MemberExpression;
        while (current is not null)
        {
            if (!IsWrapperValue(current.Member))
            {
                names.Insert(0, MemberJsonName(current.Member));
            }

            current = UnwrapMember(current.Expression);
        }

        return names.Count > 0 ? string.Join('.', names)
            : member is null ? null : MemberJsonName(member);
    }

    private static MemberExpression? UnwrapMember(Expression? expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            expression = unary.Operand;
        }

        return expression as MemberExpression;
    }

    private static bool IsWrapperValue(MemberInfo member) =>
        PatchFieldType.IsPatchField(member.DeclaringType)
        || (member.Name == nameof(Nullable<int>.Value)
            && member.DeclaringType is { } declaring
            && Nullable.GetUnderlyingType(declaring) is not null);

    private sealed class MessageLanguage(MessageCatalog messages) : ILanguageManager
    {
        private volatile MessageCatalog current = messages;

        public bool Enabled { get; set; } = true;

        public CultureInfo? Culture { get; set; } = CultureInfo.GetCultureInfo("en");

        public void Update(MessageCatalog catalog) => current = catalog;

        public string GetString(string key, CultureInfo? culture = null) =>
            (Scoped.Value ?? current).Get("http-validation." + key);
    }

    private sealed class CatalogScope(MessageCatalog? previous) : IDisposable
    {
        public void Dispose() => Scoped.Value = previous;
    }

    private sealed class ServiceScope(IServiceProvider? previous) : IDisposable
    {
        public void Dispose() => ScopedServices.Value = previous;
    }
}
