namespace Larasharp.Framework.Process;

/// <summary>Configures a sequential pipeline of processes where each step's stdout feeds the next step's stdin.</summary>
public sealed class ProcessPipe
{
    private readonly PendingProcess template;
    private readonly List<PendingProcess> steps = [];

    internal ProcessPipe(PendingProcess template)
    {
        ArgumentNullException.ThrowIfNull(template);
        this.template = template;
    }

    internal IReadOnlyList<PendingProcess> Steps => steps;

    public ProcessPipe Command(string command)
    {
        steps.Add(template.Command(command));
        return this;
    }

    public ProcessPipe WithArguments(string fileName, params string[] arguments)
    {
        steps.Add(template.WithArguments(fileName, arguments));
        return this;
    }

    public ProcessPipe Add(PendingProcess process)
    {
        ArgumentNullException.ThrowIfNull(process);
        steps.Add(process);
        return this;
    }

    public ProcessPipe Add(Func<PendingProcess, PendingProcess> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var built = configure(template);
        ArgumentNullException.ThrowIfNull(built);
        steps.Add(built);
        return this;
    }
}
