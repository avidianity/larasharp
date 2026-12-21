namespace Larasharp.App.Console.Commands.Database;

internal sealed class MigrateResetCommand(string root) : DatabaseCommand(root, "migrate:reset {--pretend} {--force}");
