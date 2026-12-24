namespace Larasharp.Framework.Database.Contracts;

/// <summary>Identifies whether a SQL source file is a migration or a query.</summary>
public enum SqlFileKind
{
    Migration,
    Query,
}
