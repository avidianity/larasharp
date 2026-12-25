namespace Larasharp.Framework.Tenancy.Router;

/// <summary>Where a request goes.</summary>
/// <param name="Address">The address of a cell, or null when the router answers itself.</param>
/// <param name="Refusal">The status of the answer of the router.</param>
internal readonly record struct Route(string? Address, int Refusal);
