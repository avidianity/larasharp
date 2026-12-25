namespace Larasharp.Tests.Integration.Tenancy.Cells.Router;

/// <summary>A request that names a tenant.</summary>
/// <param name="Method">The method.</param>
/// <param name="Host">The host that the client calls.</param>
/// <param name="Path">The path and the query.</param>
/// <param name="Answer">What the application answers when the request reaches the cell of the tenant.</param>
/// <param name="Headers">The headers.</param>
internal sealed record RoutedRequest(string Method, string Host, string Path, string Answer, params (string Name, string Value)[] Headers);
