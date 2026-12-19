namespace Larasharp.App.Console.Commands;

internal sealed class MigrateFreshCommand(string root) : DatabaseCommand(root, "migrate:fresh");
