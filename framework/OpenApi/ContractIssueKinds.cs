namespace Larasharp.Framework.OpenApi;

/// <summary>The kinds of contract findings. Each one has a message in <c>lang/en/http.json</c>.</summary>
internal static class ContractIssueKinds
{
    public const string Removed = "removed";
    public const string TypeChanged = "type_changed";
    public const string Tightened = "tightened";
    public const string NewlyRequired = "newly_required";
    public const string NoLongerReturned = "no_longer_returned";
    public const string Unbounded = "unbounded";

    public static IEnumerable<string> All => [Removed, TypeChanged, Tightened, NewlyRequired, NoLongerReturned, Unbounded];

    /// <summary>Returns the <c>lang/en</c> key of a kind's message.</summary>
    public static string MessageKey(string kind) => "http.contract_" + kind;
}
