namespace Larasharp.Framework.OpenApi;

/// <summary>One finding of the contract checks.</summary>
/// <param name="Location">Where the finding is, such as <c>POST /widgets body.name</c>.</param>
/// <param name="Kind">One of the <see cref="ContractIssueKinds"/> words.</param>
internal sealed record ContractIssue(string Location, string Kind);
