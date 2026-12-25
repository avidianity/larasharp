using Larasharp.Tests.Integration.Database;
using System.Runtime.CompilerServices;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>A fact that needs the PostgreSQL server of the integration tests.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber) => DatabaseTests.Require(this);
}
