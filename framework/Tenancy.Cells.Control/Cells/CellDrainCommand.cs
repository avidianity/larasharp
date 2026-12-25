using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Cells;

[CommandSignature("cell:drain {name}", "Stop new tenants and moves into a cell. It still serves the tenants that it has.")]
internal sealed class CellDrainCommand(ControlDatabase central, OperationConsole operations, DrainCellAction action)
    : ChangeCellCommand(central, operations, action);
