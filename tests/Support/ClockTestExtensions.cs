using Larasharp.Framework.Support;

namespace Larasharp.Tests.Support;

internal static class ClockTestExtensions
{
    /// <summary>Advances a frozen clock until the condition holds, so a timer that a background loop creates late still fires.</summary>
    internal static async Task AdvanceUntilAsync(
        this Clock clock, TimeSpan step, Func<bool> condition, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        clock.Advance(step);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
                throw new TimeoutException($"Condition was not met within {timeout.TotalSeconds:F1}s.");
            await Task.Delay(15, cancellationToken).ConfigureAwait(false);
            clock.Advance(TimeSpan.FromSeconds(1));
        }
    }
}
