namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>Says what a framework package may reference.</summary>
internal enum PackageKind
{
    /// <summary>Contracts and shared logic. References only other core packages.</summary>
    Core,

    /// <summary>An optional feature. References core packages and other features.</summary>
    Feature,

    /// <summary>Talks to one product, or brings one library for one choice. References core packages.</summary>
    Driver,
}
