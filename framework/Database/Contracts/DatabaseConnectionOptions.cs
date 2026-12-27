namespace Larasharp.Framework.Database.Contracts;

/// <summary>The settings of one database connection. Each driver package has its own type with the values that its database needs.</summary>
/// <param name="Name">The name of the connection.</param>
/// <param name="Driver">The name of the driver that opens the connection, such as <see cref="IDatabaseDriver.Name"/>.</param>
public abstract record DatabaseConnectionOptions(string Name, string Driver)
{
    /// <summary>Gets a value indicating whether a read after a write in the same scope goes to the database that took the write.</summary>
    public bool Sticky { get; init; } = true;

    /// <summary>Gets a value indicating whether reads go to another server than writes. A driver without read servers keeps false.</summary>
    public virtual bool HasReadReplica { get; }

    /// <summary>Gets the address of the database server as <c>host:port</c>, or null when the driver has no server.</summary>
    public virtual string? Server { get; }
}
