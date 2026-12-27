using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Tests.Integration.Tenancy;

internal sealed class ItemCommands : IServiceProviderModule, ICommandProvider
{
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(AddItemCommand), typeof(ListItemsCommand)];

    public void Register(IServiceCollection services)
    {
        services.AddScoped(static provider => new AddItemCommand(provider.GetRequiredService<IDatabaseConnection>()));
        services.AddScoped(static provider => new ListItemsCommand(provider.GetRequiredService<IDatabaseConnection>(), provider.GetRequiredService<ITenancy>()));
    }
}
