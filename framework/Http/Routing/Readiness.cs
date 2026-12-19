namespace Larasharp.Framework.Http.Routing;

/// <summary>The readiness report: overall status, build version and each dependency check.</summary>
internal sealed record Readiness(string Status, string Version, IReadOnlyDictionary<string, string> Checks);
