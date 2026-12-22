using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Authentication;

/// <summary>Zero-dependency OpenTelemetry-compatible tracing and metrics for authentication operations.</summary>
public static class AuthenticationTelemetry
{
    public const string SourceName = "Larasharp.Authentication";

    internal static Activity? Start(string operation, string guard)
    {
        var tags = new ActivityTagsCollection
        {
            ["auth.operation"] = operation,
            ["auth.guard"] = guard,
        };
        return AuthTrace.StartActivity($"auth.{operation}", ActivityKind.Internal, default(ActivityContext), tags);
    }

    internal static void RecordAttempt(string guard, bool succeeded) =>
        AttemptsCounter.Add(1,
            new KeyValuePair<string, object?>("auth.guard", guard),
            new KeyValuePair<string, object?>("auth.outcome", succeeded ? "succeeded" : "failed"));

    internal static void RecordFailure(string guard, string reason)
    {
        RecordAttempt(guard, succeeded: false);
        FailuresCounter.Add(1,
            new KeyValuePair<string, object?>("auth.guard", guard),
            new KeyValuePair<string, object?>("auth.reason", reason));
    }

    internal static void RecordTokenIssued(string guard) =>
        IssuedCounter.Add(1, new KeyValuePair<string, object?>("auth.guard", guard));

    internal static void RecordTokenRevoked(string guard) =>
        RevokedCounter.Add(1, new KeyValuePair<string, object?>("auth.guard", guard));

    private static readonly Meter AuthMeter = new(SourceName);
    private static readonly ActivitySource AuthTrace = new(SourceName);
    private static readonly Counter<long> AttemptsCounter = AuthMeter.CreateCounter<long>("auth.attempts", "{attempt}");
    private static readonly Counter<long> FailuresCounter = AuthMeter.CreateCounter<long>("auth.failures", "{failure}");
    private static readonly Counter<long> IssuedCounter = AuthMeter.CreateCounter<long>("auth.tokens.issued", "{token}");
    private static readonly Counter<long> RevokedCounter = AuthMeter.CreateCounter<long>("auth.tokens.revoked", "{token}");
}
