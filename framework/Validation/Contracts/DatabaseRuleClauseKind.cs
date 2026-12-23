namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Filter operator kind for a <see cref="DatabaseRuleClause"/>.</summary>
public enum DatabaseRuleClauseKind
{
    /// <summary>Matches rows where the column equals the clause value.</summary>
    Equals,

    /// <summary>Matches rows where the column does not equal the clause value.</summary>
    NotEquals,

    /// <summary>Matches rows where the column is SQL NULL.</summary>
    IsNull,

    /// <summary>Matches rows where the column is SQL NOT NULL.</summary>
    IsNotNull,
}
