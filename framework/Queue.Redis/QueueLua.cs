using System.Collections.Concurrent;

namespace Larasharp.Framework.Queue;

internal static class QueueLua
{
    private static readonly ConcurrentDictionary<string, string> Texts = new(StringComparer.Ordinal);

    public static string Text(string file) => Texts.GetOrAdd(file, Load);

    private static string Load(string file)
    {
        var resource = $"Larasharp.Framework.Queue.{file}";
        using var stream = typeof(QueueLua).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing embedded resource {resource}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
