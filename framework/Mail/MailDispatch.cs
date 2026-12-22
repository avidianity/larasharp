using System.Reflection;
using Larasharp.Framework.Events;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Mail;

internal static class MailDispatch
{
    public static ShouldQueueAttribute? QueueAttributeOf(IMailable mailable)
    {
        for (var type = mailable.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetCustomAttribute<ShouldQueueAttribute>(inherit: true) is { } attribute)
                return attribute;
        }
        return null;
    }

    public static DispatchOptions MergeOptions(ShouldQueueAttribute? attribute, DispatchOptions? explicitOptions)
    {
        var baseOptions = explicitOptions ?? new DispatchOptions();
        if (attribute is null)
            return baseOptions;
        return new DispatchOptions
        {
            Connection = baseOptions.Connection ?? attribute.Connection,
            Queue = baseOptions.Queue ?? attribute.Queue,
            Delay = baseOptions.Delay > TimeSpan.Zero
                ? baseOptions.Delay
                : attribute.DelaySeconds > 0 ? TimeSpan.FromSeconds(attribute.DelaySeconds) : TimeSpan.Zero,
            AfterCommit = baseOptions.AfterCommit ?? attribute.AfterCommit,
        };
    }
}
