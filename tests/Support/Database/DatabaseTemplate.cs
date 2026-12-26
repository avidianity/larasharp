namespace Larasharp.Tests.Support.Database;

/// <summary>A database to copy, and the text of each file that belongs to it. A path without a text is a folder.</summary>
internal sealed record DatabaseTemplate(string Name, IReadOnlyDictionary<string, string?> Files);
