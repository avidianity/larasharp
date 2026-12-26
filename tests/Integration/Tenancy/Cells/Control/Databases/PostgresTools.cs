using System.Formats.Tar;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>
/// The programs <c>pg_dump</c> and <c>pg_restore</c> of the server image in a folder of this computer, so the tests do not need an installed PostgreSQL.
/// On Linux they are copies with all their libraries, so they are normal local processes. Other systems get wrappers that use the container of the second server.
/// </summary>
internal static class PostgresTools
{
    private const string Collect = """
        set -e
        cd "$(mktemp -d)"
        for tool in pg_dump pg_restore; do
            cp "/usr/lib/postgresql/19/bin/$tool" "$tool.bin"
            ldd "$tool.bin" | grep -o '/[^ ]*' | sort -u | xargs -I{} cp -Ln {} .
        done
        mv ld-linux* loader
        for tool in pg_dump pg_restore; do
            printf '#!/bin/sh\nhere=$(dirname "$0")\nexec "$here/loader" --library-path "$here" --argv0 %s "$here/%s.bin" "$@"\n' "$tool" "$tool" > "$tool"
        done
        chmod 755 *
        tar -c .
        """;

    /// <param name="folder">The folder for the programs.</param>
    /// <param name="container">The container that runs the tools when this computer cannot.</param>
    internal static Task PrepareAsync(string folder, string container) =>
        OperatingSystem.IsLinux() ? ExtractAsync(folder) : ContainerTools.WriteAsync(folder, container);

    private static async Task ExtractAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        await Docker.ReadAsync(
            output => TarFile.ExtractToDirectoryAsync(output, folder, overwriteFiles: true),
            "run", "--rm", "--entrypoint", "sh", Docker.Image, "-c", Collect).ConfigureAwait(false);
    }
}
