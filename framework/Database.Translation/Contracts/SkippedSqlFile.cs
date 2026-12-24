namespace Larasharp.Framework.Database.Contracts;

/// <summary>Configures a whole-file skip entry for a specific target dialect.</summary>
public sealed record SkippedSqlFile(string Target, string FileName, string Reason);
