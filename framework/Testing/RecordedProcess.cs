using Larasharp.Framework.Process;
using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Testing;

/// <summary>Snapshot of a recorded process execution and its returned result.</summary>
public sealed record RecordedProcess(PendingProcess Process, IProcessResult Result);
