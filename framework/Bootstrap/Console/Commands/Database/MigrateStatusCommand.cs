using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

[CommandSignature("migrate:status", "Show migration batches and pending files.", Boots = false)]
internal sealed class MigrateStatusCommand(string root) : DatabaseCommand(root);
