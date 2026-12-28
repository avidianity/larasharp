namespace Larasharp.Framework.Testing.DriverChecks;

internal static class ContractAssert
{
    public static void That(bool condition, string rule, string detail)
    {
        if (!condition)
            throw new TestAssertionException($"Contract rule '{rule}' failed: {detail}");
    }

    public static void Equal<T>(T expected, T actual, string rule)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new TestAssertionException($"Contract rule '{rule}' failed: expected '{expected}', got '{actual}'.");
    }

    public static void InRange(TimeSpan value, TimeSpan low, TimeSpan high, string rule)
    {
        if (value < low || value > high)
            throw new TestAssertionException($"Contract rule '{rule}' failed: value {value} is outside [{low}, {high}].");
    }

    public static async Task<TException> ThrowsAsync<TException>(Func<Task> action, string rule)
        where TException : Exception
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (TException error)
        {
            return error;
        }
        catch (Exception other)
        {
            throw new TestAssertionException(
                $"Contract rule '{rule}' failed: expected {typeof(TException).Name}, got {other.GetType().Name}: {other.Message}",
                other);
        }

        throw new TestAssertionException($"Contract rule '{rule}' failed: expected {typeof(TException).Name}, but no exception was thrown.");
    }
}
