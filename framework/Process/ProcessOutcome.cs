using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Process;

internal sealed record ProcessOutcome(IProcessResult? Result, Exception? Error);
