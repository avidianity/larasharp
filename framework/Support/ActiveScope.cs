namespace Larasharp.Framework.Support;

/// <summary>Exposes the bound request or worker provider until its binding is revoked.</summary>
internal abstract class ActiveScope
{
    internal static AsyncLocal<ActiveScope?> Current { get; } = new();
    internal abstract IServiceProvider? Provider { get; }
}
