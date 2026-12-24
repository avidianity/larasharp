namespace Larasharp.Tests.Feature.Http;

internal sealed class CookieExecutionCounter
{
    private int count;

    public int Count => Volatile.Read(ref count);

    public int Increment() => Interlocked.Increment(ref count);
}
