namespace Larasharp.Tests.Support.Http;

/// <summary>A clock that moves only when a test advances it.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => now;

    public void Advance(TimeSpan delay) => now += delay;
}
