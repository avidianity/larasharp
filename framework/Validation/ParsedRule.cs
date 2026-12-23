namespace Larasharp.Framework.Validation;

/// <summary>Represents a single parsed Laravel validation rule token with its ordered parameters.</summary>
public sealed record ParsedRule(string Name, IReadOnlyList<string> Parameters);
