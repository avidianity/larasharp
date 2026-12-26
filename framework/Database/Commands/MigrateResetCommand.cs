using Larasharp.Framework.Console;

namespace Larasharp.Framework.Database.Commands;

[CommandSignature("migrate:reset {--pretend} {--force}", "Roll back all applied migrations.", Boots = false)]
internal sealed class MigrateResetCommand(IServiceProvider services) : DatabaseCommand(services);
