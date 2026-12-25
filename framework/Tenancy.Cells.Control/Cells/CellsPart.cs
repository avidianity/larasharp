using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Registers the part that creates and retires cells, and creates tenants.</summary>
internal sealed class CellsPart : IServiceProviderModule, ICommandProvider
{
    public IReadOnlyList<Type> Commands { get; } = [];

    public void Register(IServiceCollection services)
    {
    }
}
