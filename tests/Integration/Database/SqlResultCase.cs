namespace Larasharp.Tests.Integration.Database;

/// <summary>One statement, an optional query that reads its effect, and the outcome that the translation must have.</summary>
internal sealed record SqlResultCase(
    SqlResultOutcome Expected,
    string Sql,
    string? Then = null,
    bool IsMigration = false,
    (string Name, object? Value)[]? Parameters = null);
