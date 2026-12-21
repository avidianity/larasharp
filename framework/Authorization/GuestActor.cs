namespace Larasharp.Framework.Authorization;

/// <summary>Represents an unauthenticated caller denied by default unless an ability or policy allows guests.</summary>
public sealed class GuestActor : AccessActor
{
    private GuestActor()
        : base("guest")
    {
    }

    /// <summary>Shared singleton instance representing an anonymous caller.</summary>
    public static GuestActor Instance { get; } = new();
}
