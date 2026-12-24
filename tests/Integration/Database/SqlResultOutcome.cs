namespace Larasharp.Tests.Integration.Database;

internal enum SqlResultOutcome
{
    /// <summary>Both databases return the same rows.</summary>
    Same,

    /// <summary>The translator refuses the statement.</summary>
    Refused,

    /// <summary>Both databases report an error when the statement runs.</summary>
    BothFail,

    /// <summary>The translation raises an error for a value that SQLite cannot represent.</summary>
    SqliteRaises,
}
