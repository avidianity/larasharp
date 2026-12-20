namespace Larasharp.Framework.Database.Contracts;

/// <summary>Actor and request identity attached to a transactional database scope.</summary>
public sealed record DatabaseSessionContext(string Actor, string RequestId)
{
    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(RequestId);
    }
}
