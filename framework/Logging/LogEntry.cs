using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Logging;

public sealed record LogEntry(DateTimeOffset Timestamp, Severity Level, string EventName, string Json);
