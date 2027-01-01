using Larasharp.Framework.Testing.Runner.Cli;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Sharding;

internal static class ShardUnitClassifier
{
    internal static string GetClassName(IXunitTestCase testCase) =>
        testCase.TestClass.Class.FullName ?? testCase.TestClassName;

    internal static string? GetExplicitCollectionName(Type testClass) =>
        testClass.GetCustomAttributes(inherit: true)
            .OfType<ICollectionAttribute>()
            .FirstOrDefault()
            ?.Name;

    internal static (string UnitKey, string? CollectionName) Classify(Type testClass, string className, ShardGranularity granularity)
    {
        if (granularity == ShardGranularity.Collection)
        {
            var collection = GetExplicitCollectionName(testClass);
            if (!string.IsNullOrEmpty(collection))
                return ($"collection:{collection}", collection);
        }

        return ($"class:{className}", null);
    }
}
