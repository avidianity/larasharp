using Larasharp.Platform.Http;
using Larasharp.Platform.Validation.Generic;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using FluentValidation;
using FluentValidation.Resources;

namespace Larasharp.Platform.Validation;

/// <summary>
/// Global FluentValidation settings: snake_case field keys, Laravel-style field names,
/// and messages from <c>lang/en/http-validation.json</c> with no fallback.
/// </summary>
internal static class ValidationSetup
{
    private static readonly Lock Gate = new();

    public static void Apply(Messages messages)
    {
        lock (Gate)
        {
            ValidatorOptions.Global.LanguageManager = new MessageLanguage(messages);
            ValidatorOptions.Global.PropertyNameResolver = (_, member, expression) => FieldName(member, expression);
            ValidatorOptions.Global.DisplayNameResolver = (_, member, expression) =>
                FieldName(member, expression)?.Replace('_', ' ');
        }
    }

    /// <summary>Returns the JSON path of a rule's member, skipping the <c>Value</c> of an <see cref="Optional{T}"/>.</summary>
    public static string? FieldName(MemberInfo? member, LambdaExpression? expression)
    {
        var names = new List<string>();
        var current = expression?.Body as MemberExpression;
        while (current is not null)
        {
            if (!Optional.IsOptional(current.Member.DeclaringType))
            {
                names.Insert(0, JsonNamingPolicy.SnakeCaseLower.ConvertName(current.Member.Name));
            }

            current = current.Expression as MemberExpression;
        }

        return names.Count > 0 ? string.Join('.', names)
            : member is null ? null : JsonNamingPolicy.SnakeCaseLower.ConvertName(member.Name);
    }

    private sealed class MessageLanguage(Messages messages) : ILanguageManager
    {
        public bool Enabled { get; set; } = true;

        public CultureInfo? Culture { get; set; } = CultureInfo.GetCultureInfo("en");

        public string GetString(string key, CultureInfo? culture = null) => messages.Get("http-validation." + key);
    }
}
