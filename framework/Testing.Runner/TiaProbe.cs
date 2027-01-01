using System.ComponentModel;
using Larasharp.Framework.Testing.Runner.Tia;

namespace Larasharp.Framework.Testing.Runner;

/// <summary>
/// Runtime entry points invoked by incremental IL hit-map probes woven into Debug test output assemblies.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TiaProbe
{
    /// <summary>Records that the active test scope executed a method belonging to <paramref name="fileId"/>.</summary>
    public static void Hit(int fileId)
    {
        if (TiaRuntime.IsActive)
            TiaRuntime.RecordHit(fileId);
    }

    /// <summary>Begins tracking transitive file dependencies for a static constructor or module initializer.</summary>
    public static void EnterCctor(int declaringFileId)
    {
        if (TiaRuntime.IsActive)
            TiaRuntime.EnterCctor(declaringFileId);
    }

    /// <summary>Ends tracking transitive file dependencies for the current static constructor or module initializer.</summary>
    public static void LeaveCctor()
    {
        if (TiaRuntime.IsActive)
            TiaRuntime.LeaveCctor();
    }

    /// <summary>Records a runtime file read for disk-asset, SQL query, or localization dependency attribution.</summary>
    public static void RecordFileRead(string? path)
    {
        if (TiaRuntime.IsActive && !string.IsNullOrWhiteSpace(path))
            TiaRuntime.RecordFilePath(path);
    }

    /// <summary>Records a runtime file read and returns <paramref name="path"/> unchanged for inline IL call-site interception.</summary>
    public static string TrackFileRead(string path)
    {
        if (TiaRuntime.IsActive && !string.IsNullOrWhiteSpace(path))
            TiaRuntime.RecordFilePath(path);
        return path;
    }
}
