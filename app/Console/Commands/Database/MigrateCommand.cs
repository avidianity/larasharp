namespace Larasharp.App.Console.Commands.Database;

internal sealed class MigrateCommand(string root) : DatabaseCommand(root, "migrate");
