namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>SQL conversion context matching PostgreSQL's comparison, implicit, assignment, and explicit cast categories.</summary>
internal enum ConversionContext
{
    Comparison,
    Implicit,
    Assignment,
    ExplicitCast,
}
