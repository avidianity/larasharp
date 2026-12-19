namespace Larasharp.App.Console.Commands;

internal sealed class MigrateStatusCommand(string root) : DatabaseCommand(root, "migrate:status");
