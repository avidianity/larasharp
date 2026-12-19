namespace Larasharp.App.Console.Commands;

internal sealed class SeedCommand(string root) : DatabaseCommand(root, "db:seed");
