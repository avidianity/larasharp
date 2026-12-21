namespace Larasharp.Framework.Queue.Attributes;

/// <summary>Sets retry backoff delays in seconds for a job class.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class BackoffAttribute : Attribute
{
    /// <summary>Initializes a new instance of the <see cref="BackoffAttribute"/> class.</summary>
    /// <param name="seconds">The retry delays in seconds.</param>
    public BackoffAttribute(params int[] seconds)
    {
        ArgumentNullException.ThrowIfNull(seconds);
        foreach (var delay in seconds)
            ArgumentOutOfRangeException.ThrowIfNegative(delay, nameof(seconds));
        Seconds = [.. seconds];
    }

    /// <summary>Gets the retry delays in seconds.</summary>
    public IReadOnlyList<int> Seconds { get; }
}
