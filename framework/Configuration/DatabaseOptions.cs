using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

public sealed record DatabaseOptions(string Host, int Port, string Database, string Username, Secret Password)
{
    public string Driver { get; init; } = "pgsql";
    public IReadOnlyList<string> ReadHosts { get; init; } = [];
    public bool Sticky { get; init; } = true;
    public string? SslMode { get; init; }
    public int? CommandTimeoutSeconds { get; init; }
    public int? MaxPoolSize { get; init; }
    public bool RequireHistoryTriggers { get; init; } = true;
    public bool ForeignKeys { get; init; } = true;
    public int? BusyTimeoutMilliseconds { get; init; }
    public string? JournalMode { get; init; }
    public string? Synchronous { get; init; }
    public string? BasePath { get; init; }
}
