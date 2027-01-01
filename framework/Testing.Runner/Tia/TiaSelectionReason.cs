namespace Larasharp.Framework.Testing.Runner.Tia;

internal enum TiaSelectionReason
{
    NoBaseline = 0,
    NoCache = 1,
    FullInvalidation = 2,
    AlwaysRun = 3,
    Uncached = 4,
    PreviouslyFailed = 5,
    ImpactedByFile = 6,
    CachedPassed = 7,
    CachedSkipped = 8,
}
