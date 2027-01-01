using System.Diagnostics.CodeAnalysis;
using Microsoft.Testing.Platform.CommandLine;

namespace Larasharp.Tests.Unit.Testing.Runner;

internal sealed class FakeCommandLineOptions(Dictionary<string, string[]>? values = null) : ICommandLineOptions
{
    private readonly Dictionary<string, string[]> _values = values is null
        ? new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        : new Dictionary<string, string[]>(values, StringComparer.OrdinalIgnoreCase);

    public bool IsOptionSet(string optionName) => _values.ContainsKey(optionName);

    public bool TryGetOptionArgumentList(string optionName, [NotNullWhen(true)] out string[]? arguments)
    {
        if (_values.TryGetValue(optionName, out var found))
        {
            arguments = found;
            return true;
        }

        arguments = null;
        return false;
    }
}
