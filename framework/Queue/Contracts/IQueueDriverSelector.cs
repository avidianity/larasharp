namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Selects the driver for a payload before the queue decides whether to defer its push.</summary>
internal interface IQueueDriverSelector
{
    IQueueDriver ForDispatch(JobPayload payload);
}
