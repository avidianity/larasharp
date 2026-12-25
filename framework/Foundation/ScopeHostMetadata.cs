namespace Larasharp.Framework.Foundation;

/// <summary>Marks an endpoint that needs a host of its own for each isolation scope, and explains this on a host that scopes share.</summary>
internal sealed record ScopeHostMetadata(string Explanation);
