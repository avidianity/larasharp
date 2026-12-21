namespace Larasharp.Framework.Queue.Attributes;

/// <summary>Sets the default queue name for a job class.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class QueueAttribute : Attribute
{
    /// <summary>Initializes a new instance of the <see cref="QueueAttribute"/> class.</summary>
    /// <param name="name">The queue name.</param>
    public QueueAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Gets the queue name.</summary>
    public string Name { get; }
}
