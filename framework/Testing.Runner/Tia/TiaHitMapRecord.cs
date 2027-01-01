namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed record TiaHitMapRecord(
    IReadOnlyDictionary<int, string> FileTable,
    ulong[] GlobalUnattributedBits,
    IReadOnlyDictionary<int, IReadOnlyList<int>> CctorClosure,
    IReadOnlyList<TiaRecordedTest> Tests,
    string AssemblyName = "");
