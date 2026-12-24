namespace Larasharp.Framework.Validation;

/// <summary>Finds the closed form of a generic interface, such as the IEnumerable of a list type.</summary>
internal static class GenericInterface
{
    /// <summary>Returns the type itself or the first interface it implements that closes one of the definitions, or null.</summary>
    public static Type? Find(Type type, params ReadOnlySpan<Type> definitions)
    {
        if (Closes(type, definitions))
            return type;
        foreach (var candidate in type.GetInterfaces())
        {
            if (Closes(candidate, definitions))
                return candidate;
        }

        return null;
    }

    private static bool Closes(Type type, ReadOnlySpan<Type> definitions) =>
        type.IsInterface && type.IsGenericType && definitions.Contains(type.GetGenericTypeDefinition());
}
