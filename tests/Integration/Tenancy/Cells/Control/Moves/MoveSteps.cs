namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Moves;

/// <summary>How the steps of a move begin, by the side of the switch on which they are.</summary>
internal static class MoveSteps
{
    internal static readonly string[] ForwardBeforeSwitch =
        ["close tenant", "wait until the old cell", "close database", "copy it", "compare", "prepare the copy", "give tenant"];

    internal static readonly string[] ForwardAfterSwitch = ["open database", "wait until cell", "open tenant"];

    internal static readonly string[] BackBeforeSwitch =
        ["close tenant", "wait until the old cell", "close database", "copy the revoked tokens", "give tenant"];

    internal static readonly string[] BackAfterSwitch = [.. ForwardAfterSwitch, "delete database"];
}
