namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Services for packages that prepare and run jobs in the current queue scope.</summary>
public interface IPackageJobs
{
    /// <summary>Dispatches a package job using the current queue and transaction.</summary>
    Task<bool> DispatchAsync(Job job, DispatchOptions options, CancellationToken cancellationToken);

    /// <summary>Gets the types allowed in queued payloads.</summary>
    JobRegistry Registry { get; }

    /// <summary>Gets the current service scope, when available.</summary>
    IServiceProvider? Services { get; }

    /// <summary>Resolves or constructs a registered job dependency.</summary>
    object Create(Type type);
}
