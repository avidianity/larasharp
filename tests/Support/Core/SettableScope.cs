using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Tests.Support.Core;

/// <summary>An isolation scope that a test sets directly.</summary>
internal sealed class SettableScope : IIsolationScope
{
    public string? Current { get; set; }

    public Func<Func<Task>, Task> Capture()
    {
        var captured = Current;
        return async work =>
        {
            var previous = Current;
            Current = captured;
            try
            {
                await work().ConfigureAwait(false);
            }
            finally
            {
                Current = previous;
            }
        };
    }
}
