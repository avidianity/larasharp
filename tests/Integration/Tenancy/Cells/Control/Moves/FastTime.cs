using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>A clock of the control tool that runs 20 times as fast, so a test does not wait for a long limit. The clock of the database stays.</summary>
internal sealed class FastTime : TimeProvider, IServiceProviderModule
{
    private const int Speed = 20;

    public override long GetTimestamp() => System.GetTimestamp() * Speed;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        System.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? dueTime / Speed : dueTime, period);

    public void Register(IServiceCollection services) => services.AddSingleton<TimeProvider>(this);
}
