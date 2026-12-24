using System.Text;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Ends a command at one line of its output, as a lost terminal or a killed process does.</summary>
internal sealed class StoppingWriter(int lines) : TextWriter
{
    private int written;

    public override Encoding Encoding => Encoding.UTF8;

    public override void WriteLine(string? value)
    {
        if (++written == lines)
            throw new IOException("The output is closed.");
    }

    public override void Write(char value)
    {
    }
}
