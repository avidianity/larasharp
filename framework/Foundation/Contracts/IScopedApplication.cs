namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Describes an application that keeps isolation scopes apart, for packages that know nothing else about scopes.</summary>
internal interface IScopedApplication
{
    /// <summary>Gets the folder, relative to the project, of the migrations that create the tables of every scope.</summary>
    string MigrationFolder { get; }

    /// <summary>Gets the command that runs those migrations.</summary>
    string MigrateCommand { get; }

    /// <summary>Gets the sentence that names the commands to run after a new migration in that folder.</summary>
    string MigrationNextStep { get; }

    /// <summary>Gets whether <see cref="Apply"/> has a host for the addresses of the current scope. It throws without one.</summary>
    bool HasHost { get; }

    /// <summary>Returns the address with a host that reaches the current scope, or the same address without a scope.</summary>
    /// <param name="address">The configured address.</param>
    /// <param name="isOwn">
    /// Whether this application certainly serves the address.
    /// Otherwise the host changes only when it is a host of the application.
    /// </param>
    Uri Apply(Uri address, bool isOwn);

    /// <summary>
    /// Returns the address of a link that contains the current scope.
    /// Such a link also works on a host that all scopes share. Everything else is as in <see cref="Apply"/>.
    /// </summary>
    Uri ApplyToLink(Uri address, bool isOwn);

    /// <summary>Explains how to run a console command inside a scope when it runs without one, or returns null.</summary>
    string? ExplainMissingScope(string command);
}
