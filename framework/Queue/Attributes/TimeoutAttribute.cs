namespace Larasharp.Framework.Queue.Attributes;

/// <summary>Sets the attempt timeout in seconds for a job class.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class TimeoutAttribute : Attribute
{
    /// <summary>Initializes a new instance of the <see cref="TimeoutAttribute"/> class.</summary>
    /// <param name="seconds">The timeout in seconds.</param>
    public TimeoutAttribute(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(seconds, 1);
        Seconds = seconds;
    }

    /// <summary>Gets the timeout in seconds.</summary>
    public int Seconds { get; }
}
