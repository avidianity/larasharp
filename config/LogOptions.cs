using System.Collections.Frozen;

namespace Larasharp.Platform.Config;

public sealed record LogOptions(string Channel, IReadOnlyList<string> Stack, int DailyDays,
    FrozenDictionary<string, Severity> Levels);
