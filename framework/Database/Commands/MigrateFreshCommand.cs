using Larasharp.Framework.Console;

namespace Larasharp.Framework.Database.Commands;

[CommandSignature("migrate:fresh {--pretend} {--force} {--seed} {--class=}", "Rebuild a local or testing database.", Boots = false)]
internal sealed class MigrateFreshCommand(IServiceProvider services) : DatabaseCommand(services);
