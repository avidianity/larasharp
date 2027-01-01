using System.Globalization;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaSelectionPlan
{
    internal TiaSelectionPlan(
        IReadOnlyList<TiaTestSelection> entries,
        bool isFullRun,
        string? fullRunReason,
        int changedFileCount)
    {
        Entries = entries;
        IsFullRun = isFullRun;
        FullRunReason = fullRunReason;
        ChangedFileCount = changedFileCount;

        var live = new List<IXunitTestCase>();
        var replayed = new Dictionary<string, TiaTestOutcome>(StringComparer.Ordinal);
        var replayedPassed = 0;
        var replayedSkipped = 0;

        foreach (var entry in entries)
        {
            switch (entry.Decision)
            {
                case TiaTestDecision.Live:
                    live.Add(entry.TestCase);
                    break;
                case TiaTestDecision.ReplayPassed:
                    replayed[entry.TestCase.UniqueID] = TiaTestOutcome.Passed;
                    replayedPassed++;
                    break;
                case TiaTestDecision.ReplaySkipped:
                    replayed[entry.TestCase.UniqueID] = TiaTestOutcome.Skipped;
                    replayedSkipped++;
                    break;
            }
        }

        LiveTests = live;
        ReplayedOutcomes = replayed;
        ReplayedPassedCount = replayedPassed;
        ReplayedSkippedCount = replayedSkipped;
    }

    internal IReadOnlyList<TiaTestSelection> Entries { get; }

    internal IReadOnlyList<IXunitTestCase> LiveTests { get; }

    internal IReadOnlyDictionary<string, TiaTestOutcome> ReplayedOutcomes { get; }

    internal int ReplayedPassedCount { get; }

    internal int ReplayedSkippedCount { get; }

    internal int ReplayedTotalCount => ReplayedPassedCount + ReplayedSkippedCount;

    internal int TotalCount => Entries.Count;

    internal bool IsFullRun { get; }

    internal string? FullRunReason { get; }

    internal int ChangedFileCount { get; }

    internal IReadOnlyList<string> FormatSummary(bool includeDetails)
    {
        var reasonText = IsFullRun
            ? FullRunReason ?? "full run"
            : string.Create(CultureInfo.InvariantCulture, $"{ChangedFileCount} changed file(s)");

        var summary = ReplayedSkippedCount > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"Larasharp TIA: executed {LiveTests.Count}, replayed {ReplayedPassedCount} passed, {ReplayedSkippedCount} skipped, total {TotalCount} ({reasonText}).")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Larasharp TIA: executed {LiveTests.Count}, replayed {ReplayedPassedCount} passed, total {TotalCount} ({reasonText}).");

        if (!includeDetails)
            return [summary];

        var lines = new List<string>(Entries.Count + 1) { summary };
        foreach (var entry in Entries.OrderBy(static e => e.TestCase.TestCaseDisplayName, StringComparer.Ordinal))
        {
            var action = entry.Decision switch
            {
                TiaTestDecision.Live => "RUN",
                TiaTestDecision.ReplayPassed => "REPLAY(PASS)",
                TiaTestDecision.ReplaySkipped => "REPLAY(SKIP)",
                _ => "RUN",
            };
            lines.Add($"  [{action}] {entry.TestCase.TestCaseDisplayName} - {entry.Detail}");
        }

        return lines;
    }
}
