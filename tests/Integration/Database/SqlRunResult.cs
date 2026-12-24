namespace Larasharp.Tests.Integration.Database;

/// <summary>The rows of the last statement of a run, or the error that stopped the run.</summary>
internal readonly record struct SqlRunResult(string[] Rows, string? Error)
{
    public override string ToString() => Error ?? string.Join("; ", Rows);
}
