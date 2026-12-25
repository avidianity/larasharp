using System.Reflection;

namespace Larasharp.Tests.Architecture;

internal static class PackageClosure
{
    /// <summary>Follows every reference, also those of other vendors, and skips only the .NET libraries.</summary>
    internal static HashSet<string> Of(Assembly root)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>([root]);
        while (pending.TryDequeue(out var assembly))
        {
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                var name = reference.Name!;
                if (!name.StartsWith("System", StringComparison.Ordinal) && !name.StartsWith("Microsoft", StringComparison.Ordinal) && names.Add(name))
                    pending.Enqueue(Assembly.Load(reference));
            }
        }
        return names;
    }
}
