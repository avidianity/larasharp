namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed record TiaRecordedTest(
    string UniqueId,
    string DisplayName,
    string ClassName,
    TiaTestOutcome Outcome,
    bool AlwaysRun,
    ulong[] TouchedFileBits);
