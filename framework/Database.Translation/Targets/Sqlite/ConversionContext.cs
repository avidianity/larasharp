namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>SQL conversion context matching PostgreSQL's implicit, assignment, and explicit cast categories.</summary>
internal enum ConversionContext
{
    Implicit,
    Assignment,
    ExplicitCast,
}
