namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>One broken rule. The key is a line of the checked-in list, and the location helps to find the code.</summary>
internal sealed record Violation(string Key, string Location);
