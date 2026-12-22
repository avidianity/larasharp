using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Larasharp.Tests.Unit.Redis;

[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "DispatchProxy requires a public proxy type.")]
public class FakeRedisProxy : DispatchProxy
{
    private Func<MethodInfo, object?[]?, object?>? handler;

    public static T Create<T>(Func<MethodInfo, object?[]?, object?> handler)
        where T : class
    {
        var proxy = Create<T, FakeRedisProxy>();
        ((FakeRedisProxy)(object)proxy).handler = handler;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        return handler!(targetMethod, args);
    }
}
