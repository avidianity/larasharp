namespace Larasharp.App.Console.Commands.Database;

internal sealed class SeedCommand(string root) : DatabaseCommand(root, "db:seed {--class=} {--force}");
