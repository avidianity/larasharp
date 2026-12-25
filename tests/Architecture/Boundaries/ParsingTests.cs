using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Reports a file with an error once. The rules that read the file skip their test.</summary>
public sealed class ParsingTests
{
    private static readonly string[] Folders = ["app", "bootstrap", "config", "framework", "installer", "routes", "tests"];

    [Fact]
    public void TheParserUnderstandsEveryFile()
    {
        var errors = Folders.SelectMany(SourceFile.ParseAll).Where(static file => file.Error is not null)
            .Select(static file => $"  {file.Path}: {file.Error}").ToArray();
        Assert.True(errors.Length == 0,
            $"The boundary tests cannot read these files:\n{string.Join('\n', errors)}\nWhen the code compiles, the Microsoft.CodeAnalysis.CSharp "
            + "version in tests/Architecture/Larasharp.Tests.Architecture.csproj is older than the compiler of the SDK. Raise it.");
    }
}
