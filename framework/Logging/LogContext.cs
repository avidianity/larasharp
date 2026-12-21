namespace Larasharp.Framework.Logging;

public sealed record LogContext(string RequestId, string Build, string ClientVersion, string? Actor);
