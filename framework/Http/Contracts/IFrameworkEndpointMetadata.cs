namespace Larasharp.Framework.Http.Contracts;

/// <summary>Marks an opt-in framework endpoint as exempt from controller-only preflight enforcement.</summary>
public interface IFrameworkEndpointMetadata
{
    /// <summary>Gets the framework subsystem name owning this endpoint.</summary>
    string Subsystem { get; }
}
