using Larasharp.Framework.Console;

namespace Larasharp.Framework.Database.Commands;

[CommandSignature("migrate {--pretend} {--no-history-check} {--force}", "Apply outstanding migrations.", Boots = false)]
internal sealed class MigrateCommand(IServiceProvider services) : DatabaseCommand(services);
