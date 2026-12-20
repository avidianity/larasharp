namespace Larasharp.App.Console.Commands.Database;

internal sealed class MigrateStatusCommand(string root) : DatabaseCommand(root, "migrate:status");
