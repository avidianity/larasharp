namespace Larasharp.App.Console.Commands.Database;

internal sealed class MigrateRollbackCommand(string root) : DatabaseCommand(root, "migrate:rollback {--step=} {--pretend} {--force}");
