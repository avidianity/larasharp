namespace Larasharp.Tests.McpHost;

/// <summary>Identifies the service scope of one call.</summary>
internal sealed class CallMarker
{
    public Guid Id { get; } = Guid.NewGuid();
}
