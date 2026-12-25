using System.Text;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

/// <summary>Keeps the output, and stops the command at one of its steps, before the change of this step.</summary>
/// <param name="stop">Stops the command.</param>
/// <param name="step">The number of the step, from 1, or 0 for none.</param>
internal sealed class StepWriter(CancellationTokenSource stop, int step) : StringWriter
{
    private int steps;

    internal string Text => ToString();

    public override Encoding Encoding => Encoding.UTF8;

    public override void WriteLine(string? value)
    {
        base.WriteLine(value);
        if (value?.StartsWith("  ", StringComparison.Ordinal) == true && ++steps == step)
            stop.Cancel();
    }
}
