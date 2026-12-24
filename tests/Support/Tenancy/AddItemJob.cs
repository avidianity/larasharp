using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Adds an item to the database of the tenant that dispatched it.</summary>
internal sealed class AddItemJob : Job
{
    public required string Name { get; init; }

    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) =>
        context.Services!.GetRequiredService<IDatabaseConnection>()
            .ExecuteAsync($"insert into items (id, name) values ({Name}, {Name})", cancellationToken);
}
