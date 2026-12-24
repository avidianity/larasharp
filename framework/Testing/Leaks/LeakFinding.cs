namespace Larasharp.Framework.Testing.Leaks;

/// <summary>One place where data crossed.</summary>
internal sealed record LeakFinding(string Key, string Message);
