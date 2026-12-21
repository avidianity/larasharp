using FluentValidation;
using FluentValidation.Validators;
using System.Collections;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a dictionary contains at least one key (<c>in_array_keys</c>) or all required keys (<c>required_array_keys</c>).</summary>
internal sealed class DictionaryKeysValidator<T, TDict, TKey> : PropertyValidator<T, TDict>
    where TKey : notnull
{
    private readonly TKey[] keys;
    private readonly bool requireAll;
    private readonly string formattedKeys;

    public DictionaryKeysValidator(IEnumerable<TKey> keys, bool requireAll)
    {
        ArgumentNullException.ThrowIfNull(keys);
        this.keys = keys.ToArray();
        if (this.keys.Length == 0)
        {
            throw new ArgumentException("At least one key must be provided.", nameof(keys));
        }

        this.requireAll = requireAll;
        formattedKeys = string.Join(", ", this.keys);
    }

    public override string Name => requireAll ? "RequiredArrayKeysValidator" : "InArrayKeysValidator";

    public override bool IsValid(ValidationContext<T> context, TDict value)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null)
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("Values", formattedKeys);
        return requireAll
            ? keys.All(key => ContainsKey(value, key))
            : keys.Any(key => ContainsKey(value, key));
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static bool ContainsKey(object dictionary, TKey key)
    {
        if (dictionary is IDictionary nonGeneric)
        {
            return nonGeneric.Contains(key);
        }

        var method = dictionary.GetType().GetMethod("ContainsKey", [typeof(TKey)]);
        return method is not null && (bool)method.Invoke(dictionary, [key])!;
    }
}
