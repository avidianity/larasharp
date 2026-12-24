using System.Text;

namespace Larasharp.Framework.Database.Files;

/// <summary>Writes UTF-8 files without BOM in two phases: all temporary files first, then atomic renames.</summary>
internal static class AtomicFileWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    internal static void WriteAll(IReadOnlyList<SqlTranslationWorkspace.PlannedWrite> writes)
    {
        if (writes.Count == 0)
            return;

        var staged = StageAllTempFiles(writes);
        RenameAllStagedFiles(staged);
    }

    private static List<(string TempPath, string TargetPath)> StageAllTempFiles(
        IReadOnlyList<SqlTranslationWorkspace.PlannedWrite> writes)
    {
        var staged = new List<(string TempPath, string TargetPath)>(writes.Count);
        try
        {
            foreach (var write in writes)
            {
                var directory = Path.GetDirectoryName(write.FullPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                var fileName = Path.GetFileName(write.FullPath);
                var tempPath = Path.Combine(directory ?? ".", $".{fileName}.{Guid.NewGuid():N}.tmp");
                File.WriteAllText(tempPath, write.Content, Utf8NoBom);
                staged.Add((tempPath, write.FullPath));
            }
            return staged;
        }
        catch
        {
            CleanupTempFiles(staged, startIndex: 0);
            throw;
        }
    }

    private static void RenameAllStagedFiles(List<(string TempPath, string TargetPath)> staged)
    {
        var replaced = new List<string>(staged.Count);
        for (var i = 0; i < staged.Count; i++)
        {
            var (tempPath, targetPath) = staged[i];
            try
            {
                File.Move(tempPath, targetPath, overwrite: true);
                replaced.Add(targetPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CleanupTempFiles(staged, startIndex: i);
                var summary = replaced.Count == 0
                    ? "No target files were replaced."
                    : $"Files already replaced before failure: {string.Join(", ", replaced)}.";
                throw new IOException($"Failed to write '{targetPath}': {ex.Message} {summary}", ex);
            }
        }
    }

    private static void CleanupTempFiles(List<(string TempPath, string TargetPath)> staged, int startIndex)
    {
        for (var i = startIndex; i < staged.Count; i++)
            TryDelete(staged[i].TempPath);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of temporary files.
        }
    }
}
