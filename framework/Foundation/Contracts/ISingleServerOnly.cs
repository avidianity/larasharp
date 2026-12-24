namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>
/// Marks a driver or store whose state lives in one process or on one machine,
/// so multi-server startup (<c>APP_MULTI_SERVER=true</c>) refuses it.
/// </summary>
public interface ISingleServerOnly
{
    /// <summary>Gets whether this instance is currently restricted to a single server.</summary>
    bool IsSingleServerOnly => true;

    /// <summary>Gets why this driver or store cannot be shared across servers.</summary>
    string SingleServerReason { get; }

    /// <summary>Gets the recommended configuration or driver change for multi-server deployments.</summary>
    string SingleServerFix { get; }
}
