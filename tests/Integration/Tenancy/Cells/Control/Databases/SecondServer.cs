using Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;
using Npgsql;
using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;
using System.Security.Cryptography;
using Xunit;

[assembly: AssemblyFixture(typeof(SecondServer))]

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>A second PostgreSQL server in a container, and the PostgreSQL tools. All tests that copy databases share them, and the first one starts them.</summary>
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "The test runner needs a public fixture.")]
public sealed class SecondServer : IAsyncLifetime
{
    /// <summary>A locale that only the server in the container has.</summary>
    private const string OwnLocale = "de_DE.UTF-8";

    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(60);
    private readonly string container = $"larasharp-copy-{RandomNumberGenerator.GetHexString(8, lowercase: true)}";
    private readonly Lazy<Task<string>> start;

    public SecondServer() => start = new Lazy<Task<string>>(StartAsync);

    internal string Tools => Path.Combine(Path.GetTempPath(), $"{container}-tools");

    /// <summary>Gets the connection string of the administrator. The first call starts the server.</summary>
    internal Task<string> GetAddressAsync() => start.Value;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (!start.IsValueCreated)
            return;
        await Docker.RunAsync("rm", "--force", "--volumes", container).ConfigureAwait(false);
        if (Directory.Exists(Tools))
            Directory.Delete(Tools, recursive: true);
    }

    private async Task<string> StartAsync()
    {
        var tools = PostgresTools.ExtractAsync(Tools);
        await Docker.RunAsync(
            "run", "--detach", "--name", container, "--publish", "127.0.0.1::5432", "--env", $"POSTGRES_PASSWORD={CopyServer.Password}", Docker.Image,
            "sh", "-c", $"localedef -i de_DE -f UTF-8 {OwnLocale} && exec docker-entrypoint.sh postgres -c fsync=off -c full_page_writes=off -c synchronous_commit=off -c max_prepared_transactions=5").ConfigureAwait(false);
        var port = (await Docker.RunAsync("port", container, "5432").ConfigureAwait(false)).Split(':')[^1];
        var address = $"Host=127.0.0.1;Port={port};Database=postgres;Username=postgres;Password={CopyServer.Password}";
        await WaitAsync(address).ConfigureAwait(false);
        await tools.ConfigureAwait(false);
        return address;
    }

    private static async Task WaitAsync(string address)
    {
        var begin = TimeProvider.System.GetTimestamp();
        while (true)
        {
            try
            {
                await CellApp.QueryAsync("select 1", address).ConfigureAwait(false);
                return;
            }
            catch (Exception error) when (error is NpgsqlException or SocketException && TimeProvider.System.GetElapsedTime(begin) < StartLimit)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
            }
        }
    }
}
