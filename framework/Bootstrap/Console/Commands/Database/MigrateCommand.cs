using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

[CommandSignature("migrate {--pretend} {--no-history-check} {--force}", "Apply outstanding migrations.", Boots = false)]
internal sealed class MigrateCommand(string root) : DatabaseCommand(root);
