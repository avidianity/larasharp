namespace Larasharp.Tests.Unit.Tenancy.Cells;

/// <summary>A clock that tells the test when somebody reads it.</summary>
internal sealed class WatchedTime : TimeProvider
{
    public Action OnRead { get; set; } = static () => { };

    public override long GetTimestamp()
    {
        OnRead();
        return 0;
    }
}
