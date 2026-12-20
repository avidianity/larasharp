namespace Larasharp.Framework.Http.Contracts;

/// <summary>Contributes required message keys and startup validation checks to HTTP preflight.</summary>
public interface IPreflightCheck
{
    /// <summary>Message keys that must exist in <c>lang/en</c> before startup.</summary>
    IEnumerable<string> RequiredKeys => [];

    /// <summary>Runs subsystem startup checks inside a fresh service scope.</summary>
    Task CheckAsync(IServiceProvider services, CancellationToken cancellationToken) => Task.CompletedTask;
}
