namespace Larasharp.Framework.Notifications;

/// <summary>Gives a recipient class a stable <see cref="Recipient.Type"/> name that survives renames.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
public sealed class RecipientTypeAttribute : Attribute
{
    public RecipientTypeAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    /// <summary>Gets the stable recipient type name.</summary>
    public string Name { get; }
}
