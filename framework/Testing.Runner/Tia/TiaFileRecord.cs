namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed record TiaFileRecord(
    int Id,
    string Path,
    string Sha256,
    long Length,
    long LastWriteUtcTicks);
