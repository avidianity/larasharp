using System.Reflection;

namespace Larasharp.Framework.Foundation;

public static class Discovery
{
    public static IReadOnlyList<Type> Types<T>(Assembly assembly) where T : class
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return LoadTypes(assembly)
            .Where(type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters && type.IsAssignableTo(typeof(T)))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<T> Create<T>(Assembly assembly) where T : class
    {
        var types = Types<T>(assembly);
        var instances = new T[types.Count];
        for (var i = 0; i < types.Count; i++)
        {
            var type = types[i];
            if (type.GetConstructor(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                types: Type.EmptyTypes,
                modifiers: null) is null)
            {
                throw new InvalidOperationException(
                    $"Discovered type '{type.FullName}' must define a parameterless constructor.");
            }
            instances[i] = (T)Activator.CreateInstance(type, nonPublic: true)!;
        }
        return instances;
    }

    public static IReadOnlyList<T> Create<T>(Assembly assembly, IServiceProvider services) where T : class
    {
        ArgumentNullException.ThrowIfNull(services);
        var types = Types<T>(assembly);
        var instances = new T[types.Count];
        for (var i = 0; i < types.Count; i++)
            instances[i] = (T)ActivatorUtilities.CreateInstance(services, types[i]);
        return instances;
    }

    private static IEnumerable<Type> LoadTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException error)
        {
            return error.Types.OfType<Type>();
        }
    }
}
