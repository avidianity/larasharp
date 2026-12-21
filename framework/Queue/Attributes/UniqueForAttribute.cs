namespace Larasharp.Framework.Queue.Attributes;

/// <summary>Sets how long a unique job lock lasts in seconds.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class UniqueForAttribute : Attribute
{
    /// <summary>Initializes a new instance of the <see cref="UniqueForAttribute"/> class.</summary>
    /// <param name="seconds">The lock duration in seconds.</param>
    public UniqueForAttribute(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(seconds, 1);
        Seconds = seconds;
    }

    /// <summary>Gets the lock duration in seconds.</summary>
    public int Seconds { get; }
}
