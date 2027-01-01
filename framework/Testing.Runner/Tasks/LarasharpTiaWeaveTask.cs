using System.ComponentModel;
using Microsoft.Build.Framework;

namespace Larasharp.Framework.Testing.Runner.Tasks;

/// <summary>
/// Incremental MSBuild post-build task that weaves lightweight TIA method-entry probes into Debug test output assemblies.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class LarasharpTiaWeaveTask : ITask
{
    public LarasharpTiaWeaveTask()
    {
    }

    public IBuildEngine? BuildEngine { get; set; }

    public ITaskHost? HostObject { get; set; }

    public string? TargetDirectory { get; set; }

    public string? ProjectDirectory { get; set; }

#pragma warning disable CA1819 // MSBuild ITask item-list properties must be typed as ITaskItem[] for task parameter binding.
    public ITaskItem[]? Assemblies { get; set; }
#pragma warning restore CA1819

    public bool Execute()
    {
        if (Assemblies is null || Assemblies.Length == 0)
            return true;

        TiaWeaveBatch.WeavePaths(
            TargetDirectory,
            ProjectDirectory,
            Assemblies.Select(static item => item.ItemSpec),
            message => BuildEngine?.LogMessageEvent(new BuildMessageEventArgs(message, null, nameof(LarasharpTiaWeaveTask), MessageImportance.Low)),
            warning => BuildEngine?.LogWarningEvent(new BuildWarningEventArgs(null, "LRTIA001", null, 0, 0, 0, 0, warning, null, nameof(LarasharpTiaWeaveTask))));
        return true;
    }
}
