using Larasharp.Framework.Console;
using Larasharp.Framework.Queue;
using System.Globalization;

namespace Larasharp.App.Console.Commands.Queue;

internal abstract class QueueCommand(string root, string signature) : ScopedCommand<QueueManager>(root, signature)
{
    protected static int Number(Arguments args, string key, int minimum = 0) =>
        int.TryParse(args.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result >= minimum
            ? result : throw new ArgumentException(key, nameof(args));
}
