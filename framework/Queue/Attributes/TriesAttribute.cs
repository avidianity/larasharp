namespace Larasharp.Framework.Queue.Attributes;

/// <summary>Sets the maximum attempts for a job class. Zero means unlimited.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class TriesAttribute : Attribute
{
    /// <summary>Initializes a new instance of the <see cref="TriesAttribute"/> class.</summary>
    /// <param name="tries">The maximum attempts.</param>
    public TriesAttribute(int tries)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tries);
        Tries = tries;
    }

    /// <summary>Gets the maximum attempts.</summary>
    public int Tries { get; }
}
