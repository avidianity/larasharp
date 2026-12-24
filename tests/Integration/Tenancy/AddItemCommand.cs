using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Tests.Integration.Tenancy;

[CommandSignature("items:add {--name=}", "Add an item.")]
internal sealed class AddItemCommand(IDatabaseConnection database) : ConsoleCommand
{
    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        await database.ExecuteAsync($"insert into items (id, name) values ('1', {context.Option("name")})", context.CancellationToken).ConfigureAwait(false);
        return CommandExitCodes.Success;
    }
}
