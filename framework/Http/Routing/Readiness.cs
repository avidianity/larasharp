namespace Larasharp.Framework.Http.Routing;

/// <summary>The readiness report: overall status, build version and each dependency check.</summary>
public sealed record Readiness(string Status, string Version, IReadOnlyDictionary<string, string> Checks);
