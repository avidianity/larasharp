using System.Collections.Immutable;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Generators;

public sealed class SqlRowGeneratorUnitTests
{
    private static readonly MetadataReference[] CoreReferences =
    [
        MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location),
        MetadataReference.CreateFromFile(Assembly.Load("System.Collections").Location),
        MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(SqlRowAttribute).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(DbDataReader).Assembly.Location),
    ];

    [Fact]
    public void IncrementalDriverCachesOutputsAcrossUnrelatedEditsAndRecomputesOnModelChange()
    {
        const string modelV1 = """
            using Larasharp.Framework.Database;

            namespace Sample.Incremental;

            [SqlRow]
            public sealed partial record LedgerEntry(long Id, string Memo);
            """;

        const string modelV2 = """
            using Larasharp.Framework.Database;

            namespace Sample.Incremental;

            [SqlRow]
            public sealed partial record LedgerEntry(long Id, string Memo, int AmountCents);
            """;

        var token = TestContext.Current.CancellationToken;
        var compilationV1 = BuildCompilation("IncrementalAsm", modelV1, token);
        var options = new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new SqlRowGenerator().AsSourceGenerator()], driverOptions: options);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilationV1, out var out1, out _, token);
        AssertNoCompileErrors(out1);

        var withHelper = compilationV1.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("namespace Sample.Incremental; public static class Helper { public static int Two => 2; }", cancellationToken: token));
        driver = driver.RunGeneratorsAndUpdateCompilation(withHelper, out var out2, out _, token);
        AssertNoCompileErrors(out2);
        var run2Outputs = CollectOutputReasons(driver);
        Assert.NotEmpty(run2Outputs);
        Assert.All(run2Outputs, static reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));

        var compilationV2 = compilationV1.ReplaceSyntaxTree(compilationV1.SyntaxTrees[0], CSharpSyntaxTree.ParseText(modelV2, cancellationToken: token));
        driver = driver.RunGeneratorsAndUpdateCompilation(compilationV2, out var out3, out _, token);
        AssertNoCompileErrors(out3);
        Assert.Contains(IncrementalStepRunReason.Modified, CollectOutputReasons(driver));
        Assert.Contains("\"amount_cents\"", driver.GetRunResult().GeneratedTrees.Single().ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void EmitsCompilableSourcesForGenericsNestedGenericsInheritanceCaseCollisionsAndEscapes()
    {
        const string source = """
            using Larasharp.Framework.Database;

            namespace Sample.Complex;

            public abstract class RootRecord
            {
                public long RootId { get; set; }
                public int ProtectedOnly { get; protected set; }
                public int InternalOnly { get; internal set; }
            }

            public abstract class MiddleRecord : RootRecord
            {
                public virtual string Title { get; set; } = "";
                public string this[int idx] { get => ""; set { } }
            }

            [SqlRow]
            public sealed partial class LeafRecord : MiddleRecord
            {
                public override string Title { get; set; } = "";
                [SqlColumn("line1\r\n\t\0\"\\end")]
                public string RawText { get; set; } = "";
            }

            [SqlRow]
            public sealed partial class CtorOverrideRow
            {
                public CtorOverrideRow([SqlColumn("ctor_code")] string code)
                {
                    Code = code;
                }

                [SqlColumn("prop_code")]
                public string Code { get; }
                public int CODE { get; set; }
            }

            [SqlRow]
            public sealed partial record ConstrainedGenericRow<TVal, TRef, TAny>(
                TVal? ValueField,
                TRef? RefField,
                TAny? AnyField)
                where TVal : struct
                where TRef : class;

            public sealed partial class Container<TOuter>
            {
                public partial struct Inner<TInner>
                {
                    [SqlRow]
                    public sealed partial record DeepRow(TOuter OuterKey, TInner InnerKey);
                }
            }
            """;

        var (result, output) = RunOnce("ComplexAsm", source);
        Assert.Empty(result.Diagnostics);
        AssertNoCompileErrors(output);
        Assert.Equal(4, result.GeneratedTrees.Length);

        var sourcesByHint = result.GeneratedTrees.ToDictionary(static t => Path.GetFileName(t.FilePath), static t => t.ToString(), StringComparer.Ordinal);
        var leaf = sourcesByHint["Sample_Complex_LeafRecord.SqlRow.g.cs"];
        Assert.Contains("RootId =", leaf, StringComparison.Ordinal);
        Assert.Contains("\"line1\\r\\n\\t\\0\\\"\\\\end\"", leaf, StringComparison.Ordinal);
        Assert.DoesNotContain("ProtectedOnly", leaf, StringComparison.Ordinal);
        Assert.DoesNotContain("InternalOnly", leaf, StringComparison.Ordinal);

        var ctorRow = sourcesByHint["Sample_Complex_CtorOverrideRow.SqlRow.g.cs"];
        Assert.Contains("\"ctor_code\"", ctorRow, StringComparison.Ordinal);
        Assert.Contains("CODE =", ctorRow, StringComparison.Ordinal);

        var genericRow = sourcesByHint["Sample_Complex_ConstrainedGenericRow_3.SqlRow.g.cs"];
        Assert.Contains("default(TAny)", genericRow, StringComparison.Ordinal);
        Assert.Contains("(TVal?)null", genericRow, StringComparison.Ordinal);

        var deepRow = sourcesByHint["Sample_Complex_Container_1_Inner_1_DeepRow.SqlRow.g.cs"];
        Assert.Contains("partial struct Inner<TInner>", deepRow, StringComparison.Ordinal);
    }

    [Fact]
    public void EscapesCSharpKeywordsInPropertyInitializers()
    {
        const string source = """
            using Larasharp.Framework.Database;

            namespace Sample.Keywords;

            [SqlRow]
            public sealed partial class KeywordRow
            {
                public string @class { get; set; } = "";
                public int @event { get; set; }
            }
            """;

        var (result, output) = RunOnce("KeywordsAsm", source);
        Assert.Empty(result.Diagnostics);
        AssertNoCompileErrors(output);

        var generated = Assert.Single(result.GeneratedTrees).ToString();
        Assert.Contains("@class =", generated, StringComparison.Ordinal);
        Assert.Contains("@event =", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsDiagnosticsWithAccurateLocationsAndIgnoresNonPublicConstructors()
    {
        const string source = """
            using Larasharp.Framework.Database;

            namespace Sample.Diagnostics;

            [SqlRow]
            public sealed partial class ValidWithPrivateCtor
            {
                public ValidWithPrivateCtor(int id) { Id = id; }
                private ValidWithPrivateCtor(int id, string name) { Id = id; }
                public int Id { get; }
            }

            [SqlRow]
            public sealed partial class TwoPublicCtors
            {
                public TwoPublicCtors(int id) { Id = id; }
                public TwoPublicCtors(string slug) { Slug = slug; }
                public int Id { get; }
                public string Slug { get; } = "";
            }

            [SqlRow]
            public sealed partial class OnlyPrivateSetters
            {
                public int Hidden { get; private set; }
                public static int Shared { get; set; }
            }

            public sealed class NonPartialParent
            {
                [SqlRow]
                public sealed partial class ChildOfNonPartial
                {
                    public int Id { get; set; }
                }
            }
            """;

        var (result, _) = RunOnce("DiagAsm", source);
        Assert.Single(result.GeneratedTrees);

        AssertDiagnosticAtLine(result.Diagnostics, "LSDB003", 13, "TwoPublicCtors");
        AssertDiagnosticAtLine(result.Diagnostics, "LSDB002", 22, "OnlyPrivateSetters");
        AssertDiagnosticAtLine(result.Diagnostics, "LSDB001", 31, "ChildOfNonPartial");
    }

    [Fact]
    public void ParserSnakeCaseAndSpecEqualityCoverAllEdgeFields()
    {
        (string Input, string Expected)[] snakeCases =
        [
            ("HTTPServerURL", "http_server_url"),
            ("A", "a"),
            ("Item2Value", "item2_value"),
            ("_Foo__Bar", "_foo__bar"),
        ];
        foreach (var (input, expected) in snakeCases)
            Assert.Equal(expected, SqlRowParser.ToSnakeCase(input));

        var unconstrained = new SqlRowMember("Payload", "payload", "T", isValueType: false, isNullable: true, isConstructorParameter: true, isUnconstrainedTypeParameter: true);
        var constrained = new SqlRowMember("Payload", "payload", "T", isValueType: false, isNullable: true, isConstructorParameter: true, isUnconstrainedTypeParameter: false);
        Assert.NotEqual(unconstrained, constrained);

        var locA = Location.Create("a.cs", default, default);
        var locB = Location.Create("b.cs", default, default);
        var specA = new SqlRowSpec("Ns", ImmutableArray<string>.Empty, "class", "R", "R.g.cs", ImmutableArray.Create(unconstrained), null, null, locA);
        var specB = new SqlRowSpec("Ns", ImmutableArray<string>.Empty, "class", "R", "R.g.cs", ImmutableArray.Create(unconstrained), null, null, locB);

        Assert.False(specA.Equals(specB));
        Assert.False(specA.Equals((object)"not-a-spec"));
    }

    private static readonly CSharpCompilationOptions LibraryOptions =
        new(OutputKind.DynamicallyLinkedLibrary, concurrentBuild: false, nullableContextOptions: NullableContextOptions.Enable);

    private static CSharpCompilation BuildCompilation(string assemblyName, string source, CancellationToken cancellationToken)
    {
        var tree = CSharpSyntaxTree.ParseText(source, cancellationToken: cancellationToken);
        return CSharpCompilation.Create(assemblyName, [tree], CoreReferences, LibraryOptions);
    }

    private static (GeneratorDriverRunResult Result, Compilation Output) RunOnce(string assemblyName, string source)
    {
        var token = TestContext.Current.CancellationToken;
        var driver = CSharpGeneratorDriver.Create(new SqlRowGenerator())
            .RunGeneratorsAndUpdateCompilation(BuildCompilation(assemblyName, source, token), out var output, out _, token);
        return (driver.GetRunResult(), output);
    }

    private static void AssertNoCompileErrors(Compilation compilation) =>
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(static d => d.Severity == DiagnosticSeverity.Error));

    private static IncrementalStepRunReason[] CollectOutputReasons(GeneratorDriver driver) =>
        [.. Assert.Single(driver.GetRunResult().Results).TrackedOutputSteps
            .SelectMany(static kvp => kvp.Value)
            .SelectMany(static step => step.Outputs)
            .Select(static output => output.Reason)];

    private static void AssertDiagnosticAtLine(ImmutableArray<Diagnostic> diagnostics, string id, int expectedLine, string expectedType)
    {
        var diagnostic = Assert.Single(diagnostics, d => d.Id == id);
        Assert.NotEqual(Location.None, diagnostic.Location);
        Assert.Equal(expectedLine, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Contains(expectedType, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
