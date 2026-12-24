namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>What the translator knows about the evaluation of an SQL fragment. A fragment has the facts of all fragments inside it.</summary>
[Flags]
internal enum SqlFacts
{
    None = 0,

    /// <summary>The value depends on a row of a table.</summary>
    ReadsRow = 1,
    Aggregate = 1 << 1,
    Window = 1 << 2,
    Subquery = 1 << 3,

    /// <summary>The value can change within one statement, as <c>random()</c> does.</summary>
    Volatile = 1 << 4,

    /// <summary>The value stays the same within one statement, but PostgreSQL does not compute it while it plans the query, as for <c>now()</c>.</summary>
    Stable = 1 << 5,

    /// <summary>The fragment raises an error for some parameters.</summary>
    ParameterCheck = 1 << 6,

    /// <summary>The fragment raises an error for some rows.</summary>
    RowCheck = 1 << 7,

    /// <summary>PostgreSQL also raises an error for some rows. Without this fact, the check only protects a limit of SQLite.</summary>
    Failure = 1 << 8,

    /// <summary>The fragment stands for an expression with a reported problem.</summary>
    Refused = 1 << 9,

    /// <summary>The value is a <c>varchar</c> or comes from one. The value type <see cref="SqlValueType.Text"/> does not tell it from <c>text</c>.</summary>
    Varchar = 1 << 10,

    AnyCheck = ParameterCheck | RowCheck,
    DependsOnRow = ReadsRow | Aggregate | Window,
    NotConstant = DependsOnRow | Subquery | Volatile | Stable,
}
