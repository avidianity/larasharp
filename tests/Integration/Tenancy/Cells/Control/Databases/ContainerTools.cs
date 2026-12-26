namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>
/// Programs with the names <c>pg_dump</c> and <c>pg_restore</c> that run the tool in the container of the second server.
/// The programs of the image are Linux programs, so other systems cannot start them.
/// </summary>
internal static class ContainerTools
{
    /// <summary>
    /// A guard in the container ends the tool with its child processes when the input of the guard ends without a word.
    /// Only the wrapper holds the other end of that pipe, so the system closes it however the wrapper dies.
    /// The tool starts only when the guard is there. It first writes its number and then looks for the mark of the guard.
    /// The guard first sets its mark and then looks for the number, so one of them always sees the other.
    /// </summary>
    private const string Wrapper = """
        #!/usr/bin/env python3
        import os
        import subprocess
        import sys
        import uuid

        GUARD = '''
        touch "$0.guard"
        if ! read -r word; then
            touch "$0.dead"
            [ -s "$0.tool" ] && kill -s KILL -- "-$(cat "$0.tool")"
        fi
        rm -f "$0.guard" "$0.tool"
        '''
        TOOL = '''
        echo $$ > "$0.tool"
        tries=0
        until [ -e "$0.guard" ] || [ -e "$0.dead" ]; do
            tries=$((tries + 1))
            [ $tries -gt 3000 ] && echo "The guard of the tool did not start." >&2 && exit 125
            sleep 0.01
        done
        [ -e "$0.dead" ] && exit 137
        exec "$@"
        '''

        # The published ports of this computer have another address inside a container.
        if os.environ.get("PGHOST") in ("127.0.0.1", "::1", "localhost"):
            os.environ["PGHOST"] = "host.docker.internal"

        # Docker reads the values from the environment, so the command line has only the names.
        names = [name for name in os.environ if name.startswith("PG") or name == "LC_ALL"]
        environment = [part for name in names for part in ("--env", name)]
        docker = ["docker", "exec", "--interactive"]
        run = f"/tmp/{uuid.uuid4().hex}"

        guard = subprocess.Popen([*docker, "@container@", "sh", "-c", GUARD, run], stdin=subprocess.PIPE)
        code = subprocess.call([*docker, *environment, "@container@", "sh", "-c", TOOL, run, os.path.basename(sys.argv[0]), *sys.argv[1:]])
        guard.communicate(b"done\n" if code >= 0 else None)
        sys.exit(code if code >= 0 else 128 - code)
        """;

    /// <param name="folder">The folder for the programs.</param>
    /// <param name="container">The container that runs the tools. It sees the dumps under the same path as this computer.</param>
    internal static async Task WriteAsync(string folder, string container)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The tests that copy databases need a system that can start a script as a program.");
        Directory.CreateDirectory(folder);
        foreach (var tool in (string[])["pg_dump", "pg_restore"])
        {
            var path = Path.Combine(folder, tool);
            await File.WriteAllTextAsync(path, Wrapper.Replace("@container@", container, StringComparison.Ordinal)).ConfigureAwait(false);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
