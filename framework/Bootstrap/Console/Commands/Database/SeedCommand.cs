using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

[CommandSignature("db:seed {--class=} {--force}", "Seed a local or testing database.", Boots = false)]
internal sealed class SeedCommand(string root) : DatabaseCommand(root);
