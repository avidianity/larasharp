using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.OAuth;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Migrations;

public sealed class MigrationPublisherTests
{
    private const string Folder = "database/migrations/pgsql";
    private const string Name = "create_oauth_tables";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A package migration runs after the migrations that the application already has.</summary>
    [Theory]
    [InlineData(null, "20260501120059")]
    [InlineData("20260501120058_old.sql", "20260501120059")]
    [InlineData("20260501120059_zoo.sql", "20260501120100")]
    [InlineData("20991231235959_later.sql", "21000101000000")]
    [InlineData("notes.sql", "20260501120059")]
    [InlineData("zzz_without_a_time.sql", "20260501120059")]
    public async Task MigrationIsTheLastOne(string? existing, string stamp)
    {
        using var workspace = new TempWorkspace();
        if (existing is not null)
            workspace.WriteFile($"{Folder}/{existing}", "select 1;");
        var expected = $"{stamp}_{Name}.sql";

        var first = Assert.Single(await PublishAsync(workspace.Root).ConfigureAwait(true));
        Assert.Equal((new PublishedMigration(Folder, expected, IsNew: true, "Next, run 'migrate'."), $"Created {Folder}/{expected}"), (first, first.Summary));
        var written = await File.ReadAllTextAsync(workspace.PathOf(Folder, expected), Token).ConfigureAwait(true);
        Assert.Contains("create table framework.oauth_clients", written, StringComparison.Ordinal);

        await File.WriteAllTextAsync(workspace.PathOf(Folder, expected), "select 'changed by the application';", Token).ConfigureAwait(true);
        var second = Assert.Single(await PublishAsync(workspace.Root).ConfigureAwait(true));
        Assert.Equal((new PublishedMigration(Folder, expected, IsNew: false, "Next, run 'migrate'."), $"The migration already exists: {expected}"), (second, second.Summary));
        Assert.Equal("select 'changed by the application';", await File.ReadAllTextAsync(workspace.PathOf(Folder, expected), Token).ConfigureAwait(true));
    }

    /// <summary>A migration of the application may end with the same words.</summary>
    [Fact]
    public async Task OnlyTheWholeNameCounts()
    {
        using var workspace = new TempWorkspace();
        workspace.WriteFile($"{Folder}/20260101000000_undo_{Name}.sql", "select 1;");
        Assert.True(Assert.Single(await PublishAsync(workspace.Root).ConfigureAwait(true)).IsNew);
    }

    /// <summary>On Windows, the rename that publishes a file keeps it open for deletion for a moment.</summary>
    [Fact]
    public void AFileThatIsOpenForDeletionCanBeLoaded()
    {
        using var workspace = new TempWorkspace();
        workspace.WriteFile($"{Folder}/20260101000000_{Name}.sql", "select 1;");
        var file = workspace.PathOf(Folder, $"20260101000000_{Name}.sql");
        using var renamed = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.DeleteOnClose);
        Assert.Equal("select 1;", MigrationFile.Load(file).UpSql);
    }

    /// <summary>A command that loads the migrations sees no file or the whole file, and one publisher writes it.</summary>
    [Fact]
    public async Task PublishersAtTheSameTimeWriteOneWholeFile()
    {
        var expected = OAuthFiles.Read($"migrations.1_{Name}");
        using var whole = new TempWorkspace();
        whole.WriteFile($"20260101000000_{Name}.sql", expected);
        var checksum = MigrationFile.Load(whole.PathOf($"20260101000000_{Name}.sql")).Checksum;
        for (var round = 0; round < 20; round++)
        {
            using var workspace = new TempWorkspace();
            var path = workspace.CreateSubdirectory(Folder);
            using var finished = new CancellationTokenSource();
            var reader = Task.Run(() =>
            {
                while (!finished.IsCancellationRequested)
                    Assert.All(Directory.GetFiles(path, "*.sql"), file => Assert.Equal(checksum, MigrationFile.Load(file).Checksum));
            }, Token);

            var published = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => PublishAsync(workspace.Root), Token))).ConfigureAwait(true);
            await finished.CancelAsync().ConfigureAwait(true);
            await reader.ConfigureAwait(true);

            Assert.Single(published, static migrations => migrations.Single().IsNew);
            Assert.Equal(expected, await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(path)), Token).ConfigureAwait(true));
        }
    }

    /// <summary>A process that stopped in the middle leaves a file that 'migrate' ignores and the next run replaces.</summary>
    [Fact]
    public async Task AnUnfinishedFileIsReplaced()
    {
        using var workspace = new TempWorkspace();
        workspace.WriteFile($"{Folder}/{Name}.sql.tmp", "create tab");
        Assert.True(Assert.Single(await PublishAsync(workspace.Root).ConfigureAwait(true)).IsNew);
        Assert.Single(Directory.GetFiles(workspace.PathOf(Folder)));
    }

    [Fact]
    public async Task AProcessThatKeepsTheLockGivesAClearError()
    {
        using var workspace = new TempWorkspace();
        workspace.CreateSubdirectory("storage/framework");
        using var held = new FileStream(workspace.PathOf("storage", "framework", "migrations.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        var error = await Assert.ThrowsAsync<CommandFailedException>(() =>
            MigrationPublisher.PublishAsync([OAuthFiles], "pgsql", workspace.Root, TimeProvider.System, Token, TimeSpan.Zero)).ConfigureAwait(true);
        Assert.Equal("Another command is writing migrations. Try again when it has finished.", error.Message);
    }

    /// <summary>A file with the name of the folder refuses the write on every system, also for an administrator.</summary>
    [Theory]
    [InlineData("database/migrations", Folder)]
    [InlineData("storage/framework", "storage/framework")]
    public async Task ARefusedWriteNamesThePath(string blocked, string named)
    {
        using var workspace = new TempWorkspace();
        workspace.WriteFile(blocked, "");
        var error = await Assert.ThrowsAsync<CommandFailedException>(() => PublishAsync(workspace.Root)).ConfigureAwait(true);
        Assert.Equal($"Cannot write to '{Path.GetFullPath(named, workspace.Root)}'. Check the rights and the free space.", error.Message);
    }

    /// <summary>A server can have the files of the application read-only, and the command changes nothing there.</summary>
    [Fact]
    public async Task WithoutANewMigrationNothingIsWritten()
    {
        using var workspace = new TempWorkspace();
        workspace.WriteFile($"{Folder}/20260101000000_{Name}.sql", "select 1;");
        workspace.WriteFile("storage/framework", "");
        Assert.False(Assert.Single(await PublishAsync(workspace.Root).ConfigureAwait(true)).IsNew);
    }

    private static PackageSql OAuthFiles => OAuthSql.Files.Single(static files => files.Driver == "pgsql");

    private static Task<IReadOnlyList<PublishedMigration>> PublishAsync(string root) =>
        MigrationPublisher.PublishAsync([OAuthFiles], "pgsql", root, new FixedTime(), Token);

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 5, 1, 12, 0, 59, TimeSpan.Zero);
    }
}
