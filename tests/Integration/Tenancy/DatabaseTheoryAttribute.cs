using Larasharp.Tests.Integration.Database;
using System.Runtime.CompilerServices;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>A theory that needs the PostgreSQL server of the integration tests.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class DatabaseTheoryAttribute : TheoryAttribute
{
    public DatabaseTheoryAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        SkipUnless = nameof(DatabaseTests.Configured);
        SkipType = typeof(DatabaseTests);
        Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.";
    }
}
