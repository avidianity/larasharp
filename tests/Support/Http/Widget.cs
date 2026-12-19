namespace Larasharp.Tests.Support.Http;

/// <summary>A synthetic record used only by the test host.</summary>
internal sealed record Widget(long Id, string Name, int Quantity, string? Notes, IReadOnlyList<string> Tags);
