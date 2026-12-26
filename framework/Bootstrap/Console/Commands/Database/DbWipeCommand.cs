using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

[CommandSignature("db:wipe {--force}", "Drop all schemas in a local or testing database.", Boots = false)]
internal sealed class DbWipeCommand(string root) : DatabaseCommand(root);
