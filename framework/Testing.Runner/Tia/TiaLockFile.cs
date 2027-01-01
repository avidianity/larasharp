namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaLockFile : IDisposable
{
    private readonly FileStream stream;

    private TiaLockFile(FileStream stream) => this.stream = stream;

    internal static TiaLockFile Acquire(string lockPath, TimeSpan? timeout = null)
    {
        var fullPath = Path.GetFullPath(lockPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        var delayMs = 10;

        while (true)
        {
            try
            {
                var stream = new FileStream(fullPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return new TiaLockFile(stream);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(delayMs);
                delayMs = Math.Min(delayMs * 2, 100);
            }
        }
    }

    public void Dispose() => stream.Dispose();
}
