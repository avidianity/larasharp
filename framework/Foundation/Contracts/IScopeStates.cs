namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Tells which isolation scopes the application still serves, for connections that outlive the check at their start.</summary>
internal interface IScopeStates
{
    /// <summary>Gets how long a connection may stay open after its scope is no longer served.</summary>
    TimeSpan CheckInterval { get; }

    /// <summary>Reads the states of all scopes at once. The result gives the state of one scope.</summary>
    Task<Func<string, ScopeState>> ReadAsync(CancellationToken cancellationToken);
}
