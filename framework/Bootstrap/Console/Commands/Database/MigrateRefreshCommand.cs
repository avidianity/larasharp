namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

internal sealed class MigrateRefreshCommand(string root) : DatabaseCommand(root, "migrate:refresh {--pretend} {--force} {--seed} {--class=}");
