using System.Collections.ObjectModel;

namespace Larasharp.Framework.Process;

internal sealed record ProcessOptions(
    string? CommandLine,
    string? FileName,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    IReadOnlyDictionary<string, string?> Environment,
    TimeSpan? TimeoutDuration,
    TimeSpan? IdleTimeoutDuration,
    bool IsQuiet,
    string? StandardInput)
{
    public static readonly ProcessOptions Default = new(
        CommandLine: null,
        FileName: null,
        Arguments: [],
        WorkingDirectory: null,
        Environment: new ReadOnlyDictionary<string, string?>(new Dictionary<string, string?>(StringComparer.Ordinal)),
        TimeoutDuration: PendingProcess.DefaultTimeout,
        IdleTimeoutDuration: null,
        IsQuiet: false,
        StandardInput: null);
}
