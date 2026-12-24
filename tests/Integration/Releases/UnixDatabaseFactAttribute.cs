using Larasharp.Tests.Integration.Database;
using System.Runtime.CompilerServices;
using Xunit;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>A fact that needs POSIX signals and the PostgreSQL server of the integration tests.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class UnixDatabaseFactAttribute : FactAttribute
{
    public UnixDatabaseFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        SkipUnless = nameof(CanRun);
        SkipType = typeof(UnixDatabaseFactAttribute);
        Skip = "Needs POSIX signals, and TEST_DATABASE_URL of a disposable PostgreSQL server.";
    }

    public static bool CanRun => !OperatingSystem.IsWindows() && DatabaseTests.Configured;
}
