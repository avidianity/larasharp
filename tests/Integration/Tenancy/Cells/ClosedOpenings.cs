using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Fails the first connections as the driver does on macOS when the server closes one while it opens.</summary>
/// <param name="count">How many connections fail.</param>
/// <param name="isCentral">Whether they belong to the connection of the application, or to the ones that a service creates for itself.</param>
internal sealed class ClosedOpenings(int count, bool isCentral) : IServiceProviderModule
{
    private int left = count;

    /// <summary>Gets how many connections still fail.</summary>
    internal int Left => Math.Max(0, Volatile.Read(ref left));

    public void Register(IServiceCollection services)
    {
        var known = services.Last(static service => service.ServiceType == typeof(IDatabaseManager)).ImplementationFactory!;
        services.AddSingleton<IDatabaseManager>(provider => new Manager((IDatabaseManager)known(provider), this));
    }

    private sealed class Manager(IDatabaseManager known, ClosedOpenings openings) : IDatabaseManager
    {
        public bool DestructiveCommandsProhibited => known.DestructiveCommandsProhibited;

        public DatabaseConnectionOptions CentralOptions => known.CentralOptions;

        public IDatabaseConnection Connection(string? name = null) => known.Connection(name);

        public IDatabaseConnection CentralConnection() => openings.IsCentral ? Wrap(known.CentralConnection()) : known.CentralConnection();

        public DatabaseConnection CreateConnection(DatabaseConnectionOptions options, string? directory = null) =>
            openings.IsCentral ? known.CreateConnection(options, directory) : Wrap(known.CreateConnection(options, directory));

        public void ProhibitDestructiveCommands(bool prohibit = true) => known.ProhibitDestructiveCommands(prohibit);

        public IDisposable Listen(Action<QueryExecuted> listener) => known.Listen(listener);

        public IDisposable WhenQueryingForLongerThan(TimeSpan threshold, Action<QueryExecuted> listener) => known.WhenQueryingForLongerThan(threshold, listener);

        public ValueTask DisposeAsync() => known.DisposeAsync();

        [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The connection owns it.")]
        private DatabaseConnection Wrap(IDatabaseConnection connection) => new(connection.Name, connection.Driver, new Source(connection.WriteSource, openings));
    }

    private bool IsCentral => isCentral;

    private sealed class Source(DbDataSource known, ClosedOpenings openings) : DbDataSource
    {
        public override string ConnectionString => known.ConnectionString;

        protected override DbConnection CreateDbConnection() => known.CreateConnection();

        protected override ValueTask<DbConnection> OpenDbConnectionAsync(CancellationToken cancellationToken = default) =>
            Interlocked.Decrement(ref openings.left) >= 0
                ? throw new SocketException((int)SocketError.InvalidArgument)
                : known.OpenConnectionAsync(cancellationToken);

        /// <summary>The manager disposes the central source. Only the owner of this one can dispose the others.</summary>
        protected override async ValueTask DisposeAsyncCore()
        {
            if (!openings.IsCentral)
                await known.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsyncCore().ConfigureAwait(false);
        }
    }
}
