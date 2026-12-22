using Larasharp.Framework.Support;

namespace Larasharp.Framework.Foundation;

/// <summary>Throttling policy controlling how frequently an exception is reported.</summary>
public sealed class ExceptionThrottle
{
    private ExceptionThrottle(Lottery? lottery, int maxAttempts, TimeSpan window, string? key)
    {
        Lottery = lottery;
        MaxAttempts = maxAttempts;
        Window = window;
        Key = key;
    }

    /// <summary>Gets the lottery used for probabilistic throttling, if any.</summary>
    public Lottery? Lottery { get; }

    /// <summary>Gets the maximum number of reports permitted within <see cref="Window"/>, or zero when using a lottery.</summary>
    public int MaxAttempts { get; }

    /// <summary>Gets the time window for rate-limit throttling.</summary>
    public TimeSpan Window { get; }

    /// <summary>Gets an optional bucket key used to group rate-limited exceptions.</summary>
    public string? Key { get; }

    /// <summary>Creates a probabilistic throttle backed by a <see cref="Support.Lottery"/>.</summary>
    public static ExceptionThrottle FromLottery(Lottery lottery)
    {
        ArgumentNullException.ThrowIfNull(lottery);
        return new ExceptionThrottle(lottery, 0, TimeSpan.Zero, null);
    }

    /// <summary>Creates a probabilistic throttle using odds expressed as <paramref name="chances"/> out of <paramref name="outOf"/>.</summary>
    public static ExceptionThrottle Odds(int chances, int outOf) =>
        FromLottery(Support.Lottery.Odds(chances, outOf));

    /// <summary>Creates a rate-limit throttle allowing up to <paramref name="maxAttempts"/> reports per <paramref name="window"/>.</summary>
    public static ExceptionThrottle PerWindow(int maxAttempts, TimeSpan window, string? key = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxAttempts, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        return new ExceptionThrottle(null, maxAttempts, window, key);
    }

    /// <summary>Creates a rate-limit throttle allowing up to <paramref name="maxAttempts"/> reports per minute.</summary>
    public static ExceptionThrottle PerMinute(int maxAttempts, string? key = null) =>
        PerWindow(maxAttempts, TimeSpan.FromMinutes(1), key);

    /// <summary>Creates a rate-limit throttle allowing up to <paramref name="maxAttempts"/> reports per hour.</summary>
    public static ExceptionThrottle PerHour(int maxAttempts, string? key = null) =>
        PerWindow(maxAttempts, TimeSpan.FromHours(1), key);

    /// <summary>Returns a copy of this throttle scoped to a specific rate-limit bucket key.</summary>
    public ExceptionThrottle By(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new ExceptionThrottle(Lottery, MaxAttempts, Window, key);
    }
}
