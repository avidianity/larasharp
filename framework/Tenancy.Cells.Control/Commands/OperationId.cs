using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Commands;

/// <summary>Reads the argument <c>{id}</c> of the commands for one operation.</summary>
internal static class OperationId
{
    /// <exception cref="TenancyException">The argument is not an id.</exception>
    internal static Guid Read(ConsoleContext context) => Guid.TryParse(context.Argument("id"), out var id)
        ? id
        : throw new TenancyException("The id of an operation looks like 0195c8e0-5c4a-7f2a-8b1d-4f6a9c3e2b10. The command that started it printed the id.");
}
