using Larasharp.Framework.Console;

namespace Larasharp.Framework.Database.Commands;

[CommandSignature("db:seed {--class=} {--force}", "Seed a local or testing database.", Boots = false)]
internal sealed class SeedCommand(IServiceProvider services) : DatabaseCommand(services);
