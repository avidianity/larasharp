using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Support.Snapshots;

/// <summary>Compares lines with a file that is checked in next to the test.</summary>
public static class SnapshotFile
{
    /// <param name="path">The path of the file, from the root of the repository.</param>
    /// <param name="lines">The lines of today.</param>
    public static void AssertEqual(string path, IEnumerable<string> lines)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var expected = File.ReadAllLines(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), path));
        var actual = lines.Select(static line => line.TrimEnd()).ToArray();
        var copy = Path.Combine(AppContext.BaseDirectory, Path.GetFileName(path));
        File.WriteAllLines(copy, actual);
        Assert.True(expected.SequenceEqual(actual, StringComparer.Ordinal), $"The result differs from {path}. Compare it with {copy}:\n{Difference(expected, actual)}");
    }

    private static string Difference(string[] expected, string[] actual) => string.Join('\n',
        expected.Except(actual, StringComparer.Ordinal).Select(static line => "- " + line)
            .Concat(actual.Except(expected, StringComparer.Ordinal).Select(static line => "+ " + line)));
}
