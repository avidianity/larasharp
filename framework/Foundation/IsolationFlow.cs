namespace Larasharp.Framework.Foundation;

/// <summary>
/// Holds the isolation scope of each asynchronous flow for the values that <see cref="IsolatedFlow{T}"/> keeps apart.
/// Only a package that changes the scope inside a flow sets it, so it is null in every other application.
/// </summary>
internal static class IsolationFlow
{
    /// <summary>The key in the items of a request that holds the scope of that request.</summary>
    internal static readonly object RequestItem = new();
    private static readonly AsyncLocal<string?> Scope = new();

    internal static string? Current
    {
        get => Scope.Value;
        set => Scope.Value = value;
    }
}
