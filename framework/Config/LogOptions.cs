using System.Collections.Frozen;

namespace Larasharp.Framework.Config;

public sealed record LogOptions(string Channel, IReadOnlyList<string> Stack, int DailyDays,
    FrozenDictionary<string, Severity> Levels);
