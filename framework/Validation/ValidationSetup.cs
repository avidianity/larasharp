using Larasharp.Framework.Http;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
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
    private static bool initialized;

    public static void Apply(MessageCatalog messages)
    {
        lock (Gate)
        {
            if (initialized)
                return;
            ValidatorOptions.Global.LanguageManager = new MessageLanguage(messages);
            ValidatorOptions.Global.PropertyNameResolver = (_, member, expression) => FieldName(member, expression);
            ValidatorOptions.Global.DisplayNameResolver = (_, member, expression) =>
                FieldName(member, expression)?.Replace('_', ' ');
            initialized = true;
        }
    }

    /// <summary>Returns the JSON path of a rule's member, skipping the <c>Value</c> of an <see cref="PatchField{T}"/> or <see cref="Nullable{T}"/>.</summary>
    public static string? FieldName(MemberInfo? member, LambdaExpression? expression)
    {
        var names = new List<string>();
        var current = member is not null ? UnwrapMember(expression?.Body) : expression?.Body as MemberExpression;
        while (current is not null)
        {
            if (!IsWrapperValue(current.Member))
            {
                names.Insert(0, JsonNamingPolicy.SnakeCaseLower.ConvertName(current.Member.Name));
            }

            current = UnwrapMember(current.Expression);
        }

        return names.Count > 0 ? string.Join('.', names)
            : member is null ? null : JsonNamingPolicy.SnakeCaseLower.ConvertName(member.Name);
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
        public bool Enabled { get; set; } = true;

        public CultureInfo? Culture { get; set; } = CultureInfo.GetCultureInfo("en");

        public string GetString(string key, CultureInfo? culture = null) => messages.Get("http-validation." + key);
    }
}
