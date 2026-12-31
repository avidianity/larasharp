using System.Collections.Immutable;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Larasharp.Tests.Unit.Foundation.Generators;

/// <summary>The generator lists the providers of the installed packages in the class of the application that asks for them.</summary>
public sealed class PackageListGeneratorTests
{
    private const string Marked = "using Larasharp.Framework.Foundation; namespace Shop; [PackageList] internal static partial class Packages;";

    private static readonly ILookup<bool, string> Loaded = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).ToLookup(static path => Path.GetFileName(path).StartsWith("Larasharp.", StringComparison.Ordinal));

    private static readonly MetadataReference[] Platform =
        [.. Loaded[false].Append(typeof(PackageListAttribute).Assembly.Location).Select(static path => MetadataReference.CreateFromFile(path))];

    private static readonly MetadataReference[] FirstParty =
        [.. Loaded[true].Where(static path => path != typeof(PackageListAttribute).Assembly.Location).Select(static path => MetadataReference.CreateFromFile(path))];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void PackageComesAfterThePackagesThatItUsesAndNamesDecideBetweenEqualOnes()
    {
        var zebra = Package("Acme.Zebra");
        var alpha = Package("Acme.Alpha", uses: [zebra]);
        var middle = Package("Acme.Middle");

        Assert.Equal(["Acme.Middle.Provider", "Acme.Zebra.Provider", "Acme.Alpha.Provider"], List(Run(Marked, alpha, middle, zebra)));
        Assert.Equal(["Acme.Middle.Provider", "Acme.Zebra.Provider", "Acme.Alpha.Provider"], List(Run(Marked, zebra, middle, alpha)));
    }

    [Fact]
    public void PackageComesAfterAnotherOneThatItUsesThroughALibrary()
    {
        var zebra = Package("Acme.Zebra");
        var library = Compile("Acme.Library", "public class Library { public Acme.Zebra.Provider? Used; }", zebra);
        var alpha = Compile("Acme.Alpha", Provider("Acme.Alpha") + " public class User { public Library? Used; }", zebra, library);

        Assert.Equal(["Acme.Zebra.Provider", "Acme.Alpha.Provider"], List(Run(Marked, alpha, library, zebra)));
    }

    [Fact]
    public void FirstPartyPackagesNameTheirProviders()
    {
        string[] expected =
        [
            "Larasharp.Framework.Mcp.McpServiceProvider",
            "Larasharp.Framework.OAuth.OAuthServiceProvider",
            "Larasharp.Framework.Tenancy.TenancyServiceProvider",
            "Larasharp.Framework.Tenancy.CellsTenancyServiceProvider",
        ];
        Assert.Equal(expected, List(Run(Marked, FirstParty)).Where(expected.Contains));
    }

    [Fact]
    public void KeepsDiscoveredConstructorsWithoutRootingUnrelatedClasses()
    {
        var source = Marked + """
            internal sealed class Local : Larasharp.Framework.Foundation.Contracts.IServiceProviderModule
            {
                public void Register(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
            }
            internal abstract class Base : Larasharp.Framework.Foundation.Contracts.IServiceProviderModule
            {
                public void Register(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
            }
            internal sealed class Child : Base;
            internal sealed class Generic<T> : Base;
            internal sealed class Other : System.IDisposable
            {
                private sealed class Hidden : Base;
                public void Dispose() { }
            }
            """;
        var generated = Assert.Single(Run(source).Sources);
        foreach (var name in new[] { "Local", "Child" })
            Assert.Contains($"\"Shop.{name}\", ", generated, StringComparison.Ordinal);
        foreach (var name in new[] { "Base", "Generic" })
            Assert.DoesNotContain($"Shop.{name}", generated, StringComparison.Ordinal);
        Assert.Contains("\"Shop.Other+Hidden\", ", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Shop.Other.Hidden", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Shop.Other\"", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[System.Obsolete]")]
    [InlineData("[System.Obsolete(\"Drain old jobs only\", true)]")]
    public void ObsoleteTypesDoNotBreakTheBuild(string attribute)
    {
        var source = Marked + $$"""
            {{attribute}}
            internal sealed class Legacy : Larasharp.Framework.Database.Contracts.ISeeder
            {
                public System.Threading.Tasks.Task SeedAsync(Larasharp.Framework.Database.Contracts.IDatabaseConnection connection,
                    System.Threading.CancellationToken token) => System.Threading.Tasks.Task.CompletedTask;
            }
            """;
        Assert.Contains("\"Shop.Legacy\", ", Assert.Single(Run(source, FirstParty).Sources), StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsListenerEventsAndConcreteImplementations()
    {
        var source = Marked + """
            internal interface IEvent;
            internal sealed class Derived : IEvent;
            internal sealed class Job : Larasharp.Framework.Queue.Job
            {
                public override System.Threading.Tasks.Task HandleAsync(Larasharp.Framework.Queue.JobContext context,
                    System.Threading.CancellationToken token) => System.Threading.Tasks.Task.CompletedTask;
            }
            internal sealed class Notice : Larasharp.Framework.Notifications.Notification
            {
                public override System.Collections.Generic.IReadOnlyList<string> Via(Larasharp.Framework.Notifications.Recipient recipient) => [];
            }
            internal sealed class Policy : Larasharp.Framework.Authorization.Contracts.IPolicy<Derived>
            {
                public bool Allows(Larasharp.Framework.Authorization.AccessActor actor, Derived resource) => true;
            }
            internal sealed class Listener : Larasharp.Framework.Events.Contracts.IListener<IEvent>
            {
                public System.Threading.Tasks.Task HandleAsync(IEvent value, System.Threading.CancellationToken token) =>
                    System.Threading.Tasks.Task.CompletedTask;
            }
            internal sealed class Seed : Larasharp.Framework.Tenancy.Contracts.ITenantSeeder
            {
                public System.Threading.Tasks.Task SeedAsync(Larasharp.Framework.Database.Contracts.IDatabaseConnection connection,
                    System.Threading.CancellationToken token) => System.Threading.Tasks.Task.CompletedTask;
            }
            internal sealed class Handler : Larasharp.Framework.Http.Controllers.Controller;
            """;
        var generated = Assert.Single(Run(source, FirstParty).Sources);
        foreach (var name in new[] { "Derived", "Listener", "Seed", "Handler", "Job", "Notice", "Policy" })
            Assert.Contains($"\"Shop.{name}\", ", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void EmitsClrReflectionNamesForDeeplyNestedAndGlobalNestedTypes()
    {
        var source = """
            [Larasharp.Framework.Foundation.PackageList]
            internal static partial class Packages;

            internal sealed class GlobalOuter
            {
                private sealed class GlobalInner : Larasharp.Framework.Foundation.Contracts.IServiceProviderModule
                {
                    public void Register(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
                }
            }

            namespace Shop.@event
            {
                internal sealed class Outer
                {
                    private sealed class Middle
                    {
                        private sealed class Inner : Larasharp.Framework.Foundation.Contracts.IServiceProviderModule
                        {
                            public void Register(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
                        }
                    }
                }
            }
            """;
        var generated = Assert.Single(Run(source).Sources);
        Assert.Contains("\"GlobalOuter+GlobalInner\", ", generated, StringComparison.Ordinal);
        Assert.Contains("\"Shop.event.Outer+Middle+Inner\", ", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void CyclicPackageReferencesBreakDeterministicallyWithoutCrashing()
    {
        var betaStub = Compile("Acme.Beta", Provider("Acme.Beta"));
        var alpha = Compile("Acme.Alpha", Provider("Acme.Alpha") + " public class UseBeta { public Acme.Beta.Provider? Used; }", betaStub);
        var beta = Compile("Acme.Beta", Provider("Acme.Beta") + " public class UseAlpha { public Acme.Alpha.Provider? Used; }", alpha);

        Assert.Equal(["Acme.Alpha.Provider", "Acme.Beta.Provider"], List(Run(Marked, beta, alpha)));
        Assert.Equal(["Acme.Alpha.Provider", "Acme.Beta.Provider"], List(Run(Marked, alpha, beta)));
    }

    [Fact]
    public void ApplicationWithoutPackagesGetsAnEmptyList() => Assert.Empty(List(Run(Marked)));

    [Fact]
    public void OnlyTheMarkedClassGetsCode() =>
        Assert.Empty(Run("internal static partial class Packages;", Package("Acme.Alpha")).Sources);

    /// <summary>A test project sees the internal list of the application, and must not get a second one.</summary>
    [Fact]
    public void ProjectThatSeesTheInternalsOfTheApplicationUsesItsList()
    {
        var alpha = Package("Acme.Alpha");
        var application = Run("[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Shop\")]\n" + Marked.Replace("using Larasharp.Framework.Foundation;", "", StringComparison.Ordinal)
            .Replace("[PackageList]", "[Larasharp.Framework.Foundation.PackageList]", StringComparison.Ordinal), "Application", alpha).Compilation;
        var tests = Run("internal static class Test { internal static int Count => Shop.Packages.All().Length; }", alpha, Reference(application));

        Assert.Empty(tests.Sources);
    }

    [Fact]
    public void ClassInTheGlobalNamespaceGetsTheList() =>
        Assert.Equal(["Acme.Alpha.Provider"], List(Run("[Larasharp.Framework.Foundation.PackageList] static partial class Installed;", Package("Acme.Alpha"))));

    [Theory]
    [InlineData("namespace Shop.@event; [Larasharp.Framework.Foundation.PackageList] static partial class Packages;")]
    [InlineData("[Larasharp.Framework.Foundation.PackageList] static partial class @event;")]
    [InlineData("[Larasharp.Framework.Foundation.PackageList] static partial class @record;")]
    public void KeywordAsANameGetsTheList(string source)
    {
        var result = Run(source, Package("Acme.Alpha"));
        Assert.Empty(result.Diagnostics);
        Assert.Equal(["Acme.Alpha.Provider"], List(result));
    }

    [Fact]
    public void ProviderThatTwoPackagesNameIsListedOnce()
    {
        var alpha = Package("Acme.Alpha");
        var beta = Compile("Acme.Beta", "[assembly: Larasharp.Framework.Foundation.PackageProvider<Acme.Alpha.Provider>]", alpha);
        Assert.Equal(["Acme.Alpha.Provider"], List(Run(Marked, beta, alpha)));
    }

    [Theory]
    [InlineData("static partial class Outer { [Larasharp.Framework.Foundation.PackageList] static partial class Packages; }")]
    [InlineData("[Larasharp.Framework.Foundation.PackageList] static partial class Packages<T>;")]
    public void ClassThatCannotReceiveTheListIsAnError(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = Run(source);
        var error = Assert.Single(result.Diagnostics);
        Assert.Equal("LSFD001", error.Id);
        Assert.Equal(source.LastIndexOf("Packages", StringComparison.Ordinal), error.Location.SourceSpan.Start);
        Assert.Equal("The class 'Packages' with [PackageList] must be a top-level class without type parameters", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty(result.Sources);
    }

    [Fact]
    public void ProviderThatTheApplicationCannotCreateIsAnError()
    {
        var hidden = Compile("Acme.Hidden", Provider("Acme.Hidden").Replace("public sealed", "internal sealed", StringComparison.Ordinal));
        var result = Run(Marked, hidden, Package("Acme.Alpha"));

        var error = Assert.Single(result.Diagnostics);
        Assert.Equal("LSFD002", error.Id);
        Assert.Contains("Acme.Hidden.Provider", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(["Acme.Alpha.Provider"], List(result));
    }

    [Fact]
    public void ProviderWithoutAParameterlessConstructorDoesNotCompile()
    {
        var source = Provider("Acme.Alpha").Replace("Provider : ", "Provider(int number) : ", StringComparison.Ordinal);
        var errors = Create("Acme.Alpha", source).GetDiagnostics(Token).Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains(errors, static error => error.Id == "CS0310");
    }

    [Fact]
    public void EditOfTheApplicationKeepsTheCachedList()
    {
        var before = Create("Shop", Marked, Package("Acme.Alpha"));
        var options = new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new PackageListGenerator().AsSourceGenerator()], driverOptions: options);
        driver = driver.RunGenerators(before, Token);

        driver = driver.RunGenerators(before.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Unrelated;", cancellationToken: Token)), Token);
        Assert.Equal([IncrementalStepRunReason.Cached], Reasons(driver));

        driver = driver.RunGenerators(before.AddReferences(Package("Acme.Beta")), Token);
        Assert.Equal([IncrementalStepRunReason.Modified], Reasons(driver));
    }

    private static IncrementalStepRunReason[] Reasons(GeneratorDriver driver) =>
    [
        .. driver.GetRunResult().Results.Single().TrackedOutputSteps
            .SelectMany(static step => step.Value).SelectMany(static step => step.Outputs).Select(static output => output.Reason),
    ];

    private static string Provider(string name) => $$"""
        [assembly: Larasharp.Framework.Foundation.PackageProvider<{{name}}.Provider>]
        namespace {{name}}
        {
            public sealed class Provider : Larasharp.Framework.Foundation.Contracts.IServiceProviderModule
            {
                public void Register(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
            }
        }
        """;

    private static PortableExecutableReference Package(string name, params MetadataReference[] uses) =>
        Compile(name, Provider(name) + string.Concat(uses.Select((use, index) =>
            $"\npublic class Uses{index} {{ public {Path.GetFileNameWithoutExtension(use.Display)}.Provider? Used; }}")), uses);

    private static PortableExecutableReference Compile(string name, string source, params MetadataReference[] references) =>
        Reference(Create(name, source, references));

    private static CSharpCompilation Create(string name, string source, params MetadataReference[] references) => CSharpCompilation.Create(
        name,
        [CSharpSyntaxTree.ParseText(source, cancellationToken: Token)],
        [.. Platform, .. references],
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static PortableExecutableReference Reference(Compilation compilation)
    {
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream, cancellationToken: Token);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        return MetadataReference.CreateFromImage(ImmutableArray.Create(stream.ToArray()), filePath: compilation.AssemblyName + ".dll");
    }

    private static Result Run(string source, params MetadataReference[] references) => Run(source, "Shop", references);

    private static Result Run(string source, string name, params MetadataReference[] references)
    {
        var driver = CSharpGeneratorDriver.Create(new PackageListGenerator())
            .RunGeneratorsAndUpdateCompilation(Create(name, source, references), out var output, out var diagnostics, Token);
        Assert.DoesNotContain(output.GetDiagnostics(Token), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return new(output, diagnostics, [.. driver.GetRunResult().GeneratedTrees.Select(static tree => tree.ToString())]);
    }

    private static string[] List(Result result) =>
    [
        .. Assert.Single(result.Sources).Split('\n').Select(static line => line.Trim())
            .Where(static line => line.StartsWith("new global::", StringComparison.Ordinal))
            .Select(static line => line["new global::".Length..^"(),".Length]),
    ];

    private sealed record Result(Compilation Compilation, ImmutableArray<Diagnostic> Diagnostics, string[] Sources);
}
