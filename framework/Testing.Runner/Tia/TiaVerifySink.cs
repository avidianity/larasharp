using System.Collections.Concurrent;
using System.Globalization;
using Xunit.Sdk;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaVerifySink : IMessageSink
{
    private readonly IMessageSink inner;
    private readonly Dictionary<string, TiaTestSelection> selectionsById;
    private readonly HashSet<string> predictedLiveIds;
    private readonly ConcurrentDictionary<string, MissedFailure> missed = new(StringComparer.Ordinal);
    private int totalFailures;

    internal TiaVerifySink(IMessageSink inner, TiaSelectionPlan predictedPlan)
    {
        this.inner = inner;
        PredictedTotalCount = predictedPlan.TotalCount;
        selectionsById = new Dictionary<string, TiaTestSelection>(predictedPlan.Entries.Count, StringComparer.Ordinal);
        predictedLiveIds = new HashSet<string>(predictedPlan.LiveTests.Count, StringComparer.Ordinal);

        foreach (var entry in predictedPlan.Entries)
        {
            selectionsById[entry.TestCase.UniqueID] = entry;
            if (entry.Decision == TiaTestDecision.Live)
                predictedLiveIds.Add(entry.TestCase.UniqueID);
        }
    }

    internal int PredictedLiveCount => predictedLiveIds.Count;

    internal int PredictedTotalCount { get; }

    internal int TotalFailures => Volatile.Read(ref totalFailures);

    internal IReadOnlyCollection<MissedFailure> MissedFailures => missed.Values.ToArray();

    public bool OnMessage(IMessageSinkMessage message)
    {
        if (message is ITestFailed failed)
        {
            Interlocked.Increment(ref totalFailures);
            if (!predictedLiveIds.Contains(failed.TestCaseUniqueID))
            {
                var selection = selectionsById.GetValueOrDefault(failed.TestCaseUniqueID);
                var name = selection?.TestCase.TestCaseDisplayName ?? failed.TestCaseUniqueID;
                var detail = selection?.Detail ?? "not selected";
                missed.TryAdd(failed.TestCaseUniqueID, new MissedFailure(failed.TestCaseUniqueID, name, detail));
            }
        }

        return inner.OnMessage(message);
    }

    internal IReadOnlyList<string> FormatReport(IEnumerable<string> changedFiles)
    {
        var missedList = MissedFailures
            .OrderBy(static m => m.DisplayName, StringComparer.Ordinal)
            .ToArray();

        if (missedList.Length == 0)
        {
            return
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Larasharp TIA verify: PASS - all {TotalFailures} failure(s) were within TIA's predicted set ({PredictedLiveCount}/{PredictedTotalCount} selected)."),
            ];
        }

        var lines = new List<string>(missedList.Length + 2)
        {
            string.Create(
                CultureInfo.InvariantCulture,
                $"Larasharp TIA verify: FAIL - TIA missed {missedList.Length} failing test(s) not in predicted selection ({PredictedLiveCount}/{PredictedTotalCount}):"),
        };
        foreach (var item in missedList)
            lines.Add($"  - {item.DisplayName} (predicted: {item.PredictedDetail})");

        var changed = changedFiles.Distinct(StringComparer.Ordinal).OrderBy(static p => p, StringComparer.Ordinal).ToArray();
        lines.Add(changed.Length > 0
            ? "  Changed files: " + string.Join(", ", changed)
            : "  Changed files: (none)");
        return lines;
    }

    internal sealed record MissedFailure(string UniqueId, string DisplayName, string PredictedDetail);
}
