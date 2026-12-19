using Larasharp.Framework.Authorization;

namespace Larasharp.Framework.Logging;

public sealed record LogContext(string RequestId, string Build, string ClientVersion, AccessActor? Actor);
