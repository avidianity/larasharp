using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

[CommandSignature("migrate:reset {--pretend} {--force}", "Roll back all applied migrations.", Boots = false)]
internal sealed class MigrateResetCommand(string root) : DatabaseCommand(root);
