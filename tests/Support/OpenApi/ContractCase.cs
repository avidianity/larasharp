using System.Text.Json.Nodes;

namespace Larasharp.Tests.Support.OpenApi;

/// <summary>One request generated from the contract, with the field the server must reject, or none for the valid baseline.</summary>
internal sealed record ContractCase(string Name, string Method, string Path, JsonObject Body, string? Field);
