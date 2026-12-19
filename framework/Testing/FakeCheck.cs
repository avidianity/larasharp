namespace Larasharp.Framework.Testing;

internal static class FakeCheck
{
    public static void That(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
