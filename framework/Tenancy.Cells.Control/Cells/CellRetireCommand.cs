using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Cells;

[CommandSignature("cell:retire {name} {--server-gone}", "End an empty cell and block its database login, or remove one that never became active.")]
internal sealed class CellRetireCommand(ControlDatabase central, OperationConsole operations, RetireCellAction action)
    : ChangeCellCommand(central, operations, action);
