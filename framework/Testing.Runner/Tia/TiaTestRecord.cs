namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed record TiaTestRecord(
    int Id,
    string UniqueId,
    string DisplayName,
    string ClassName,
    TiaTestOutcome LastOutcome,
    ulong[] TouchedFiles,
    bool AlwaysRun,
    string AssemblyName = "");
