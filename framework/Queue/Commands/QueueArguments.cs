using Larasharp.Framework.Console;
using System.Globalization;

namespace Larasharp.Framework.Queue.Commands;

/// <summary>Reads the options of the queue commands, and names the option when its value is wrong.</summary>
internal static class QueueArguments
{
    internal static int Number(Arguments args, string key, int minimum = 0) =>
        int.TryParse(args.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result >= minimum
            ? result : throw new ArgumentException(key, nameof(args));

    internal static long LongNumber(Arguments args, string key, long minimum = 0) =>
        long.TryParse(args.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result >= minimum
            ? result : throw new ArgumentException(key, nameof(args));

    internal static string? OptionalNonEmpty(Arguments args, string key)
    {
        if (!args.Has(key))
            return null;
        var value = args.Get(key);
        return string.IsNullOrWhiteSpace(value) ? throw new ArgumentException(key, nameof(args)) : value;
    }
}
