using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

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

    public static CancellationTokenSource CleanupTokenSource() => new(TimeSpan.FromSeconds(30));

    public static int ParseInt(string? value, string rule) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new TestAssertionException($"Contract rule '{rule}' failed: expected integer value, got '{value}'.");

    public static async Task<T> RunAsync<T>(Func<Task<T>> action, string rule)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception error) when (error is not TestAssertionException and not OperationCanceledException)
        {
            throw new TestAssertionException($"Contract rule '{rule}' failed: unexpected {error.GetType().Name}: {error.Message}", error);
        }
    }

    public static void JsonEqual(string expectedJson, string? actualJson, string rule)
    {
        if (actualJson is null)
            throw new TestAssertionException($"Contract rule '{rule}' failed: expected JSON '{expectedJson}', got null.");
        try
        {
            if (!JsonNode.DeepEquals(JsonNode.Parse(expectedJson), JsonNode.Parse(actualJson)))
                throw new TestAssertionException($"Contract rule '{rule}' failed: expected JSON '{expectedJson}', got '{actualJson}'.");
        }
        catch (JsonException error)
        {
            throw new TestAssertionException($"Contract rule '{rule}' failed: malformed JSON '{actualJson}'.", error);
        }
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
