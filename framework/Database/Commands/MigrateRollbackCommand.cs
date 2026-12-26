using Larasharp.Framework.Console;

namespace Larasharp.Framework.Database.Commands;

[CommandSignature("migrate:rollback {--step=} {--pretend} {--force}", "Roll back the last migration batch.", Boots = false)]
internal sealed class MigrateRollbackCommand(IServiceProvider services) : DatabaseCommand(services);
