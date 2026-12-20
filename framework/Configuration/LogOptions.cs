using System.Collections.Frozen;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

public sealed record LogOptions(string Channel, IReadOnlyList<string> Stack, int DailyDays,
    FrozenDictionary<string, Severity> Levels)
{
    public Secret? SlackWebhook { get; init; }
}
