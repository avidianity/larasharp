using Larasharp.Framework.Console;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Names the path when the system refuses to write, because the console hides the text of other errors.</summary>
internal static class WriteRefusal
{
    internal static bool Is(Exception error) => error is IOException or UnauthorizedAccessException;

    internal static CommandFailedException Of(string path, Exception error) =>
        new($"Cannot write to '{Path.GetFullPath(path)}'. Check the rights and the free space.", error);
}
