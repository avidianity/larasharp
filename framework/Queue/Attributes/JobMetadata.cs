using System.Collections.Concurrent;
using System.Reflection;

namespace Larasharp.Framework.Queue.Attributes;

internal sealed record JobMetadata(
    string? Connection,
    string? Queue,
    int? Tries,
    int? MaxExceptions,
    TimeSpan? Timeout,
    IReadOnlyList<TimeSpan>? Backoff,
    bool HasFailOnTimeoutAttribute,
    bool OverridesFailOnTimeout,
    TimeSpan? UniqueFor,
    bool OverridesUniqueFor)
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly ConcurrentDictionary<Type, JobMetadata> Cache = new();

    public static JobMetadata For(Type jobType) => Cache.GetOrAdd(jobType, Build);

    private static JobMetadata Build(Type type)
    {
        var backoff = type.GetCustomAttribute<BackoffAttribute>(inherit: true);
        var timeout = type.GetCustomAttribute<TimeoutAttribute>(inherit: true);
        var uniqueFor = type.GetCustomAttribute<UniqueForAttribute>(inherit: true);
        return new JobMetadata(
            Connection: type.GetCustomAttribute<ConnectionAttribute>(inherit: true)?.Name,
            Queue: type.GetCustomAttribute<QueueAttribute>(inherit: true)?.Name,
            Tries: type.GetCustomAttribute<TriesAttribute>(inherit: true)?.Tries,
            MaxExceptions: type.GetCustomAttribute<MaxExceptionsAttribute>(inherit: true)?.MaxExceptions,
            Timeout: timeout is null ? null : TimeSpan.FromSeconds(timeout.Seconds),
            Backoff: backoff?.Seconds.Select(seconds => TimeSpan.FromSeconds(seconds)).ToArray(),
            HasFailOnTimeoutAttribute: type.IsDefined(typeof(FailOnTimeoutAttribute), inherit: true),
            OverridesFailOnTimeout: IsOverridden(type, nameof(Job.FailOnTimeout)),
            UniqueFor: uniqueFor is null ? null : TimeSpan.FromSeconds(uniqueFor.Seconds),
            OverridesUniqueFor: IsOverridden(type, nameof(Job.UniqueFor)));
    }

    private static bool IsOverridden(Type type, string propertyName) =>
        type.GetProperty(propertyName, Flags)?.GetMethod?.DeclaringType != typeof(Job);
}
