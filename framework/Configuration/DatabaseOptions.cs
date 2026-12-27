using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

public sealed record DatabaseOptions(string Host, int Port, string Database, string Username, Secret Password)
{
    private readonly string driver = "pgsql";

    public string Driver
    {
        get => driver;
        init => driver = NormalizeDriver(value);
    }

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
    public string? DatabaseDirectory { get; init; }
    public string? BasePath { get; init; }

    internal static string NormalizeDriver(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value;
        return string.Create(value.Length, value, static (span, text) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = char.ToLowerInvariant(text[i]);
        });
    }
}
