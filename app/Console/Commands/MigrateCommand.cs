namespace Larasharp.App.Console.Commands;

internal sealed class MigrateCommand(string root) : DatabaseCommand(root, "migrate");
