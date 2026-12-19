namespace Larasharp.Platform.Database;

public sealed record AppliedMigration(string Name, string Checksum, int Batch);
