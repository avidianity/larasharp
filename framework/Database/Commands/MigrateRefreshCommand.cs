using Larasharp.Framework.Console;

namespace Larasharp.Framework.Database.Commands;

[CommandSignature("migrate:refresh {--pretend} {--force} {--seed} {--class=}", "Roll back and re-run all migrations.", Boots = false)]
internal sealed class MigrateRefreshCommand(IServiceProvider services) : DatabaseCommand(services);
