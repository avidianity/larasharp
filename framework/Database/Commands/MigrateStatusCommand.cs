using Larasharp.Framework.Console;

namespace Larasharp.Framework.Database.Commands;

[CommandSignature("migrate:status", "Show migration batches and pending files.", Boots = false)]
internal sealed class MigrateStatusCommand(IServiceProvider services) : DatabaseCommand(services);
