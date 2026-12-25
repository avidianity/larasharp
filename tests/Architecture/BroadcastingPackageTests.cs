using System.Reflection;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Drivers;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class BroadcastingPackageTests
{
    private const string Vendor = "BouncyCastle.Cryptography";

    [Fact]
    public void OnlyTheEncryptionPackageBringsTheCryptographyLibrary()
    {
        var core = Closure(typeof(BroadcastManager).Assembly);
        Assert.Contains("Larasharp.Foundation", core);
        Assert.DoesNotContain(Vendor, core);
        Assert.DoesNotContain(Vendor, Closure(typeof(RedisBroadcastDriver).Assembly));

        Assert.Contains(Vendor, Closure(typeof(BroadcastEncrypter).Assembly));
        Assert.Contains(Vendor, Closure(typeof(PusherBroadcastDriver).Assembly));
    }

    /// <summary>Follows every reference, also those of other vendors, and skips only the .NET libraries.</summary>
    private static HashSet<string> Closure(Assembly root)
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
