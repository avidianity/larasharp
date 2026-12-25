using Microsoft.CodeAnalysis;

namespace Larasharp.Framework.Foundation.Generators;

/// <summary>The place of a class in the source. A <see cref="Location"/> would keep the old compilation in memory.</summary>
internal record struct ClassPosition(int Start, int Length, FileLinePositionSpan Lines)
{
    internal static ClassPosition Of(Location location) =>
        new(location.SourceSpan.Start, location.SourceSpan.Length, location.GetLineSpan());

    internal readonly Location ToLocation() => Location.Create(Lines.Path, new(Start, Length), Lines.Span);
}
