using System.Collections.Frozen;

namespace Larasharp.Framework.Configuration;

public sealed record LogOptions(string Channel, IReadOnlyList<string> Stack, int DailyDays,
    FrozenDictionary<string, Severity> Levels);
