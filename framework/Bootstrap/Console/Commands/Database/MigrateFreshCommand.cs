namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

internal sealed class MigrateFreshCommand(string root) : DatabaseCommand(root, "migrate:fresh {--pretend} {--force} {--seed} {--class=}");
