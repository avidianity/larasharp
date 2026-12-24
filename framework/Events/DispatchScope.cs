using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Events;

/// <summary>Tells a dispatcher whether the service scope that created it still lives.</summary>
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "The service container creates it.")]
internal sealed class DispatchScope : IDisposable
{
    internal bool Ended { get; private set; }

    public void Dispose() => Ended = true;
}
