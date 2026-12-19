using Larasharp.Framework.Queue;

namespace Larasharp.Tests.Support.Queue;

internal static class Journals
{
    public static Journal Of(JobContext context) => (Journal)context.Services!.GetService(typeof(Journal))!;
}
