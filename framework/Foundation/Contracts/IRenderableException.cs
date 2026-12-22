using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Allows an exception type to render its own response for a host context.</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Contract intentionally implemented by renderable exception types.")]
public interface IRenderableException
{
    /// <summary>Renders a response for the given host context, or returns <see langword="null"/> to fall back to default rendering.</summary>
    object? Render(object context);
}
