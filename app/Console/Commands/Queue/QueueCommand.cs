using Larasharp.Framework.Console;
using Larasharp.Framework.Queue;
using System.Globalization;

namespace Larasharp.App.Console.Commands.Queue;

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

    protected static async Task CheckErrorAsync(Func<TextWriter, Task<int>> operation)
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        if (await operation(error).ConfigureAwait(false) != 0)
        {
            var message = error.ToString().Trim();
            throw new InvalidOperationException(message.Length > 0 ? message : null);
        }
    }
}
