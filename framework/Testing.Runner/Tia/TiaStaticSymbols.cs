namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed record TiaStaticSymbols(
    IReadOnlyList<string> DeclaredSymbols,
    IReadOnlyList<string> ReferencedSymbols)
{
    internal static TiaStaticSymbols Empty { get; } = new([], []);
}
