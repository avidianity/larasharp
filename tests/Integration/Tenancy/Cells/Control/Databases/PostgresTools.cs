using System.Formats.Tar;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>
/// The programs <c>pg_dump</c> and <c>pg_restore</c> of the server image, with all their libraries, in a folder of this computer.
/// So the tests do not need an installed PostgreSQL, and the programs are still normal local processes that a test can kill.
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

    internal static async Task ExtractAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        await Docker.ReadAsync(
            output => TarFile.ExtractToDirectoryAsync(output, folder, overwriteFiles: true),
            "run", "--rm", "--entrypoint", "sh", Docker.Image, "-c", Collect).ConfigureAwait(false);
    }
}
