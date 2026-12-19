using System.Threading.Channels;

namespace Larasharp.Tests.Support.Http;

/// <summary>A scoped service that records its disposal, to prove request scopes are cleaned up.</summary>
internal sealed class ScopeProbe(Channel<ScopeProbe> disposed) : IDisposable
{
    public void Dispose() => disposed.Writer.TryWrite(this);
}
