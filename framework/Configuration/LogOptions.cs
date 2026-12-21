using System.Collections.Frozen;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

public sealed record LogOptions(string Channel, IReadOnlyList<string> Stack, int DailyDays,
    FrozenDictionary<string, Severity> Levels)
{
    public Severity DefaultLevel { get; init; } = Severity.Info;

    public Secret? SlackWebhook { get; init; }

    public Severity LevelFor(string channel) =>
        Levels.TryGetValue(channel, out var level) ? level : DefaultLevel;
}
