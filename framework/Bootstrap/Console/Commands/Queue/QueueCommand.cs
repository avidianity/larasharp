using Larasharp.Framework.Console;
using Larasharp.Framework.Queue;
using System.Globalization;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

internal abstract class QueueCommand(string root, string signature) : ScopedCommand<QueueManager>(root, signature)
{
    protected static int Number(Arguments args, string key, int minimum = 0) =>
        int.TryParse(args.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result >= minimum
            ? result : throw new ArgumentException(key, nameof(args));

    protected static long LongNumber(Arguments args, string key, long minimum = 0) =>
        long.TryParse(args.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result >= minimum
            ? result : throw new ArgumentException(key, nameof(args));

    protected static string? OptionalNonEmpty(Arguments args, string key)
    {
        if (!args.Has(key))
            return null;
        var value = args.Get(key);
        return string.IsNullOrWhiteSpace(value) ? throw new ArgumentException(key, nameof(args)) : value;
    }
}
