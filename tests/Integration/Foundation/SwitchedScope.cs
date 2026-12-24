using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Tests.Integration.Foundation;

/// <summary>An isolation scope that the test sets.</summary>
internal sealed class SwitchedScope : IIsolationScope
{
    public string? Current { get; set; }

    public Func<Func<Task>, Task> Capture()
    {
        var captured = Current;
        return work =>
        {
            Current = captured;
            return work();
        };
    }
}
