using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Collections.Immutable;
using System.Data.Common;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqlRowGeneratorTests
{
    [Fact]
    public void GeneratesISqlRowForRecordsStructsClassesAndNestedTypes()
    {
        const string source = """
            using Larasharp.Framework.Database.Contracts;
            using System;

            namespace Demo.Rows;

            [SqlRow]
            public sealed partial record UserRow(
                Guid Id,
                string EmailAddress,
                [SqlColumn("bio_text")] string? Bio,
                int? LoginCount);

            [SqlRow]
            public partial record struct TagRow(int Id, string Name);

            [SqlRow]
            public sealed partial class MutableRow
            {
                public int OrderId { get; set; }
                [SqlColumn("total_cents")]
                public long TotalAmount { get; init; }
                public string? Note { get; set; }
                public static string Ignored { get; set; } = "";
            }

            [SqlRow]
            public partial struct PointRow
            {
                public int X { get; set; }
                public int Y { get; set; }
            }

            public static partial class Outer
            {
                [SqlRow]
                public sealed partial record NestedRow(Guid IPAddressId, string Label);
            }
            """;

        var result = RunGenerator(source);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(5, result.GeneratedTrees.Length);

        var userCode = result.GeneratedTrees.Single(tree => tree.FilePath.EndsWith("Demo_Rows_UserRow.SqlRow.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("partial record UserRow : global::Larasharp.Framework.Database.Contracts.ISqlRow<UserRow>", userCode, StringComparison.Ordinal);
        Assert.Contains("\"email_address\"", userCode, StringComparison.Ordinal);
        Assert.Contains("\"bio_text\"", userCode, StringComparison.Ordinal);
        Assert.Contains("\"login_count\"", userCode, StringComparison.Ordinal);
        Assert.Contains("reader.IsDBNull(__ord2) ? null : reader.GetFieldValue<string>(__ord2)", userCode, StringComparison.Ordinal);
        Assert.Contains("reader.IsDBNull(__ord3) ? (int?)null : reader.GetFieldValue<int>(__ord3)", userCode, StringComparison.Ordinal);

        var nestedCode = result.GeneratedTrees.Single(tree => tree.FilePath.EndsWith("Demo_Rows_Outer_NestedRow.SqlRow.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("partial class Outer", nestedCode, StringComparison.Ordinal);
        Assert.Contains("\"ip_address_id\"", nestedCode, StringComparison.Ordinal);

        var mutableCode = result.GeneratedTrees.Single(tree => tree.FilePath.EndsWith("Demo_Rows_MutableRow.SqlRow.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("TotalAmount =", mutableCode, StringComparison.Ordinal);
        Assert.DoesNotContain("Ignored", mutableCode, StringComparison.Ordinal);
    }

    [Fact]
    public void GeneratesGlobalNamespaceTypeAndCompilesCleanly()
    {
        const string source = """
            using Larasharp.Framework.Database.Contracts;

            [SqlRow]
            public sealed partial record GlobalRow(int Id, string Label);
            """;

        var (driverResult, outputCompilation) = RunGeneratorWithCompilation(source);
        Assert.Empty(driverResult.Diagnostics);
        Assert.Empty(outputCompilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public void ReportsDiagnosticsForNonPartialAndEmptyTypes()
    {
        const string source = """
            using Larasharp.Framework.Database.Contracts;

            namespace Demo.Bad;

            [SqlRow]
            public sealed record NotPartialRow(int Id);

            public static class NonPartialOuter
            {
                [SqlRow]
                public sealed partial record NestedInNonPartial(int Id);
            }

            [SqlRow]
            public sealed partial class EmptyRow
            {
                public int ReadOnlyProp => 1;
            }
            """;

        var result = RunGenerator(source);
        Assert.Contains(result.Diagnostics, d => d.Id == "LSDB001" && d.GetMessage(CultureInfo.InvariantCulture).Contains("NotPartialRow", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Id == "LSDB001" && d.GetMessage(CultureInfo.InvariantCulture).Contains("NestedInNonPartial", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Id == "LSDB002" && d.GetMessage(CultureInfo.InvariantCulture).Contains("EmptyRow", StringComparison.Ordinal));
    }

    [Fact]
    public void ValueModelsSupportIncrementalEqualityAndSnakeCaseBoundaries()
    {
        Assert.Equal("user_id", SqlRowParser.ToSnakeCase("UserId"));
        Assert.Equal("ip_address", SqlRowParser.ToSnakeCase("IPAddress"));
        Assert.Equal("already_snake", SqlRowParser.ToSnakeCase("Already_Snake"));
        Assert.Equal("id", SqlRowParser.ToSnakeCase("Id"));

        var m1 = new SqlRowMember("Id", "id", "int", isValueType: true, isNullable: false, isConstructorParameter: true);
        var m2 = new SqlRowMember("Id", "id", "int", isValueType: true, isNullable: false, isConstructorParameter: true);
        var m3 = new SqlRowMember("Name", "name", "string", isValueType: false, isNullable: true, isConstructorParameter: false);
        Assert.Equal(m1, m2);
        Assert.Equal(m1.GetHashCode(), m2.GetHashCode());
        Assert.True(m1.Equals((object)m2));
        Assert.False(m1.Equals(m3));
        Assert.False(m1.Equals((object)"other"));

        var s1 = new SqlRowSpec("Ns", ImmutableArray.Create("partial class Outer"), "record", "Row", "Row.g.cs", ImmutableArray.Create(m1), null, null);
        var s2 = new SqlRowSpec("Ns", ImmutableArray.Create("partial class Outer"), "record", "Row", "Row.g.cs", ImmutableArray.Create(m2), null, null);
        var s3 = new SqlRowSpec("Ns", ImmutableArray<string>.Empty, "record", "Row", "Row.g.cs", ImmutableArray.Create(m3), "LSDB001", "err");
        Assert.Equal(s1, s2);
        Assert.Equal(s1.GetHashCode(), s2.GetHashCode());
        Assert.True(s1.Equals((object)s2));
        Assert.False(s1.Equals(s3));
        Assert.False(s1.Equals((object)"other"));
        Assert.NotEqual(s1.GetHashCode(), s3.GetHashCode());
    }

    private static GeneratorDriverRunResult RunGenerator(string source) =>
        RunGeneratorWithCompilation(source).Result;

    private static (GeneratorDriverRunResult Result, Compilation OutputCompilation) RunGeneratorWithCompilation(string source)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrWhiteSpace(assembly.Location))
            .Select(assembly => MetadataReference.CreateFromFile(assembly.Location))
            .Cast<MetadataReference>()
            .Concat([
                MetadataReference.CreateFromFile(typeof(SqlRowAttribute).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(DbDataReader).Assembly.Location),
            ])
            .Distinct()
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "GeneratorTestAssembly",
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new SqlRowGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out _);
        return (driver.GetRunResult(), outputCompilation);
    }
}
