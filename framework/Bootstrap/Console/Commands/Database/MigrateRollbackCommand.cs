using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

[CommandSignature("migrate:rollback {--step=} {--pretend} {--force}", "Roll back the last migration batch.", Boots = false)]
internal sealed class MigrateRollbackCommand(string root) : DatabaseCommand(root);
