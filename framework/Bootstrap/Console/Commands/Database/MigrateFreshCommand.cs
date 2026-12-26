using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

[CommandSignature("migrate:fresh {--pretend} {--force} {--seed} {--class=}", "Rebuild a local or testing database.", Boots = false)]
internal sealed class MigrateFreshCommand(string root) : DatabaseCommand(root);
