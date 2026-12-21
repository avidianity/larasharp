namespace Larasharp.Framework.Queue.Attributes;

/// <summary>Sets the default queue connection for a job class.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class ConnectionAttribute : Attribute
{
    /// <summary>Initializes a new instance of the <see cref="ConnectionAttribute"/> class.</summary>
    /// <param name="name">The connection name.</param>
    public ConnectionAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Gets the connection name.</summary>
    public string Name { get; }
}
