namespace Larasharp.Framework.Database.Contracts;

/// <summary>Actor and request identity attached to a transactional database scope.</summary>
public sealed record DatabaseSessionContext(string Actor, string RequestId)
{
    /// <summary>Requires an actor and a request identifier.</summary>
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(RequestId);
    }
}
