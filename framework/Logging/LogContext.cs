using Larasharp.Platform.Authorization;

namespace Larasharp.Platform.Logging;

public sealed record LogContext(string RequestId, string Build, string ClientVersion, AccessActor? Actor);
