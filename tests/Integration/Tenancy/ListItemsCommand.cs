using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Tests.Integration.Tenancy;

[CommandSignature("items:list", "List the items.")]
internal sealed class ListItemsCommand(IDatabaseConnection database, ITenancy tenancy) : ConsoleCommand
{
    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        var name = await database.ScalarAsync<string>(SqlQuery.Raw("select name from items"), context.CancellationToken).ConfigureAwait(false);
        context.Output.Line($"{tenancy.Required.Code}: {name ?? "none"}");
        return CommandExitCodes.Success;
    }
}
