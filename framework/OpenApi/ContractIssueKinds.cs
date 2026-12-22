namespace Larasharp.Framework.OpenApi;

/// <summary>The kinds of contract findings. Each one has a message in <c>lang/en/http.json</c>.</summary>
public static class ContractIssueKinds
{
    /// <summary>An operation, parameter, body, response, or property was removed.</summary>
    public const string Removed = "removed";

    /// <summary>A schema type, format, or output enum changed incompatibly.</summary>
    public const string TypeChanged = "type_changed";

    /// <summary>An input constraint became stricter than the released contract.</summary>
    public const string Tightened = "tightened";

    /// <summary>An optional or absent input became required.</summary>
    public const string NewlyRequired = "newly_required";

    /// <summary>A previously required output property is no longer always returned.</summary>
    public const string NoLongerReturned = "no_longer_returned";

    /// <summary>An input string, array, or number lacks required upper or lower bounds.</summary>
    public const string Unbounded = "unbounded";

    /// <summary>Gets every contract issue kind.</summary>
    public static IEnumerable<string> All => [Removed, TypeChanged, Tightened, NewlyRequired, NoLongerReturned, Unbounded];

    /// <summary>Returns the <c>lang/en</c> key of a kind's message.</summary>
    public static string MessageKey(string kind) => "http.contract_" + kind;
}
