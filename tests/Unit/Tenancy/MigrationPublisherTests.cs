using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>A package migration runs after the migrations that the application already has.</summary>
public sealed class MigrationPublisherTests
{
    private const string Folder = "database/migrations/pgsql";
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 59, TimeSpan.Zero);

    [Theory]
    [InlineData(null, "20260501120059_new.sql")]
    [InlineData("20260501120058_old.sql", "20260501120059_new.sql")]
    [InlineData("20260501120059_zoo.sql", "20260501120100_new.sql")]
    [InlineData("20991231235959_later.sql", "21000101000000_new.sql")]
    [InlineData("notes.sql", "20260501120059_new.sql")]
    [InlineData("zzz_without_a_time.sql", "20260501120059_new.sql")]
    public async Task MigrationIsTheLastOne(string? existing, string expected)
    {
        using var workspace = new TempWorkspace();
        if (existing is not null)
            workspace.WriteFile($"{Folder}/{existing}", "select 1;");

        Assert.Contains($"Created {Folder}/{expected}", await PublishAsync(workspace).ConfigureAwait(true), StringComparison.Ordinal);
        Assert.Contains($"The migration already exists: {expected}", await PublishAsync(workspace).ConfigureAwait(true), StringComparison.Ordinal);

        Assert.Equal("select 2;", await File.ReadAllTextAsync(workspace.PathOf(Folder, expected), TestContext.Current.CancellationToken).ConfigureAwait(true));
    }

    private static async Task<string> PublishAsync(TempWorkspace workspace)
    {
        var output = new StringWriter();
        await using var lifetime = output.ConfigureAwait(false);
        var context = new ConsoleContext(new Arguments(), new(output), new(TextReader.Null, output, false), cancellationToken: TestContext.Current.CancellationToken);
        await MigrationPublisher.PublishAsync(context, workspace.Root, Folder, "new", "select 2;", Now).ConfigureAwait(false);
        return output.ToString();
    }
}
