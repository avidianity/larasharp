namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>The kinds of named objects that can take a name before PostgreSQL chooses a default name.</summary>
internal enum SqliteObjectKind
{
    /// <summary>A table or view.</summary>
    Relation,

    /// <summary>A separately created index.</summary>
    Index,

    /// <summary>A primary key or unique constraint.</summary>
    Key,

    /// <summary>A check constraint.</summary>
    Check,

    /// <summary>A foreign key.</summary>
    ForeignKey,
}
