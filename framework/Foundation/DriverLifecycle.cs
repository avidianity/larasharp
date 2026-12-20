using Larasharp.Framework.Foundation.Contracts;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Foundation;

internal sealed class DriverLifecycle
{
    private static readonly ConditionalWeakTable<IInitializable, DriverLifecycle> Drivers = new();
    private readonly Lock gate = new();
    private Task? setup;

    internal static Task InitializeAsync(object driver, CancellationToken token) =>
        driver is IInitializable initializable
            ? Drivers.GetOrCreateValue(initializable).StartAsync(initializable, token)
            : Task.CompletedTask;

    private Task StartAsync(IInitializable driver, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (setup is null or { IsCanceled: true } or { IsFaulted: true })
                setup = driver.InitializeAsync(token);
            return setup.WaitAsync(token);
        }
    }
}
