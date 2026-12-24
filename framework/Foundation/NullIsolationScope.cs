using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation;

internal sealed class NullIsolationScope : IIsolationScope
{
    public static NullIsolationScope Instance { get; } = new();

    public string? Current => null;

    public Func<Func<Task>, Task> Capture() => static work => work();
}
