namespace Larasharp.Framework.Authorization;

public abstract class AccessActor
{
    private protected AccessActor(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }

    /// <summary>True when this actor represents an unauthenticated guest caller.</summary>
    public bool IsGuest => this is GuestActor;
}
