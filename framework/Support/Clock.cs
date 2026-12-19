namespace Larasharp.Framework.Support;

public sealed class Clock : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => Now();

    private DateTimeOffset? frozen;

    public DateTimeOffset Now() => frozen ?? DateTimeOffset.UtcNow;

    public DateOnly Today() => DateOnly.FromDateTime(Now().UtcDateTime);

    public void Freeze(DateTimeOffset instant) => frozen = instant.ToUniversalTime();

    public void Advance(TimeSpan duration) =>
        frozen = (frozen ?? throw new InvalidOperationException("Freeze the clock first.")).Add(duration);

    public EntityId<T> NewId<T>() => new(Guid.CreateVersion7(Now()));

    public void Resume() => frozen = null;
}
