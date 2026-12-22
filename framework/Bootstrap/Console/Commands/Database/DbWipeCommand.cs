namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

internal sealed class DbWipeCommand(string root) : DatabaseCommand(root, "db:wipe {--force}");
