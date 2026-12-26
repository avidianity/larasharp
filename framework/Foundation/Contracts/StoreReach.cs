namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Who sees a write to a store. A later value reaches further than an earlier one.</summary>
public enum StoreReach
{
    /// <summary>Only this process.</summary>
    Process,

    /// <summary>Every process of this machine.</summary>
    Machine,

    /// <summary>Every server.</summary>
    Everywhere,
}
