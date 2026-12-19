namespace Larasharp.Framework.Database;

public sealed record AppliedMigration(string Name, string Checksum, int Batch);
