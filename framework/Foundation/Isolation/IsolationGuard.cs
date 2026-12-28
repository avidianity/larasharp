using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Foundation.Exceptions;

namespace Larasharp.Framework.Foundation.Isolation;

/// <summary>Keeps an object with scoped keys or paths inside the isolation scope that created it.</summary>
public sealed class IsolationGuard(IIsolationScope isolation, string subject)
{
    private readonly string? owner = isolation.Current;

    /// <summary>Rejects use outside the original isolation scope.</summary>
    public void EnsureCurrent()
    {
        if (!string.Equals(isolation.Current, owner, StringComparison.Ordinal))
            throw new IsolationScopeMismatchException(subject);
    }
}
