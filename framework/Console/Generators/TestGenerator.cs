using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Stubs;

namespace Larasharp.Framework.Console.Generators;

internal sealed class TestGenerator : IGenerator
{
    private static readonly StubGenerator FeatureStub = new("make:test {name} {--unit}", ["Tests", "Test"], ("FeatureTest", "tests/Feature/{{name}}Tests.cs"));
    private static readonly StubGenerator UnitStub = new("make:test {name} {--unit}", ["Tests", "Test"], ("UnitTest", "tests/Unit/{{name}}Tests.cs"));

    public string Signature => "make:test {name} {--unit}";

    public IEnumerable<SourceFile> Render(Arguments arguments) => Render(arguments, "Larasharp.App", "Larasharp.Tests");

    internal static IEnumerable<SourceFile> Render(Arguments arguments, string appNamespace, string testNamespace) =>
        (arguments.Has("unit") ? UnitStub : FeatureStub).Render(arguments, appNamespace, testNamespace);
}
