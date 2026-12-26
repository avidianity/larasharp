using Larasharp.Framework.Console;

namespace Larasharp.Framework.Database.Commands;

[CommandSignature("db:wipe {--force}", "Drop all schemas in a local or testing database.", Boots = false)]
internal sealed class DbWipeCommand(IServiceProvider services) : DatabaseCommand(services);
