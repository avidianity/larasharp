using Larasharp.Framework.Foundation;

namespace Larasharp.App.Bootstrap;

internal static class Exceptions
{
    internal static void Configure(ExceptionConfiguration exceptions)
    {
        ArgumentNullException.ThrowIfNull(exceptions);
        // Configure exception reporting, mapping, throttling, context, and custom rendering here.
    }
}
