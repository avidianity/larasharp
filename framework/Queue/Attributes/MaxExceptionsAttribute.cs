namespace Larasharp.Framework.Queue.Attributes;

/// <summary>Sets the maximum unhandled exceptions allowed before a job fails.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class MaxExceptionsAttribute : Attribute
{
    /// <summary>Initializes a new instance of the <see cref="MaxExceptionsAttribute"/> class.</summary>
    /// <param name="maxExceptions">The maximum unhandled exceptions.</param>
    public MaxExceptionsAttribute(int maxExceptions)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxExceptions, 1);
        MaxExceptions = maxExceptions;
    }

    /// <summary>Gets the maximum unhandled exceptions.</summary>
    public int MaxExceptions { get; }
}
