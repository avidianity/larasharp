namespace Larasharp.Framework.Foundation;

/// <summary>The public key in the address of a request that selected its isolation scope. It is a feature of that request.</summary>
/// <param name="Value">The key as the client sent it.</param>
internal sealed record ScopeKey(string Value);
