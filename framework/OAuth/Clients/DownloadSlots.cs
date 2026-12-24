using System.Diagnostics;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Limits concurrent downloads, so neither one slow host nor one caller can use every slot.</summary>
/// <param name="perCallerAndHost">How many slots of one host a caller can hold.</param>
/// <param name="perCaller">How many slots a caller can hold.</param>
/// <param name="perHost">How many slots a host can hold.</param>
/// <param name="total">How many slots there are.</param>
internal sealed class DownloadSlots(int perCallerAndHost, int perCaller, int perHost, int total)
{
    private readonly KeyedSlots callerHosts = new(perCallerAndHost);
    private readonly KeyedSlots callers = new(perCaller);
    private readonly KeyedSlots hosts = new(perHost);
    private readonly KeyedSlots all = new(total);

    /// <summary>Runs work when every limit has a free slot, or returns null when that takes too long.</summary>
    /// <remarks>Work waits for the narrowest limit first, so it never holds a shared slot while its own caller is the reason to wait.</remarks>
    internal Task<T?> RunAsync<T>(string caller, string host, TimeSpan patience, Func<Task<T?>> work, CancellationToken cancellationToken)
        where T : class
    {
        var started = Stopwatch.GetTimestamp();
        (KeyedSlots Slots, string Key)[] limits = [(callerHosts, $"{caller}\n{host}"), (callers, caller), (hosts, host), (all, string.Empty)];
        return EnterAsync(0);

        Task<T?> EnterAsync(int index) => index == limits.Length
            ? work()
            : limits[index].Slots.RunAsync(limits[index].Key, Remaining(), () => EnterAsync(index + 1), cancellationToken);

        TimeSpan Remaining()
        {
            var remaining = patience - Stopwatch.GetElapsedTime(started);
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }
}
