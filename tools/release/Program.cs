using System.Diagnostics;
using System.Text.RegularExpressions;

try
{
    var repo = new Repository(Directory.GetCurrentDirectory());
    switch (args)
    {
        case ["self-test"]:
            Checks.Run();
            break;
        case ["image", var repository]:
            repo.BuildImage(repository);
            break;
        case ["version"]:
            Console.WriteLine(repo.Next());
            break;
        case ["release:patch", var commit, var from] when from.StartsWith("--from=", StringComparison.Ordinal):
            Console.WriteLine(repo.Patch(commit, from[7..]));
            break;
        default:
            Console.Error.WriteLine("Expected version, image <repository>, self-test or release:patch <sha> --from=vX.Y.Z");
            return 2;
    }
    return 0;
}
catch (InvalidOperationException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

internal sealed partial class Repository(string root)
{
    [GeneratedRegex(@"\A(?<type>[a-z]+)(?:\([^)\r\n]+\))?(?<breaking>!)?: ")]
    private static partial Regex Header();

    [GeneratedRegex(@"(?m)^BREAKING[ -]CHANGE: ")]
    private static partial Regex Breaking();

    private static string Kind(string message)
    {
        var header = Header().Match(message);
        return header.Groups["breaking"].Success || Breaking().IsMatch(message)
            ? "major" : header.Groups["type"].Value;
    }

    private static Version? Parse(string tag) =>
        tag.Length > 0 && tag[0] == 'v' && Version.TryParse(tag.AsSpan(1), out var version) &&
        version.Build >= 0 && version.Revision < 0 && tag == $"v{version}" ? version : null;

    private IEnumerable<Version> Versions(params string[] options) =>
        Git(["tag", .. options]).Split('\n').Select(Parse).OfType<Version>();

    [GeneratedRegex(@"\A[a-z0-9]+(?:[._-][a-z0-9]+)*\z")]
    private static partial Regex RepositoryName();

    internal void BuildImage(string repository)
    {
        var tag = Next();
        if (!RepositoryName().IsMatch(repository))
        {
            throw new InvalidOperationException("Expected a lowercase local repository name.");
        }
        var name = $"{repository}:{tag}";
        if (Run("docker", "image", "ls", "--quiet", name).Length != 0)
        {
            throw new InvalidOperationException($"Image {name} already exists.");
        }
        Run("docker", "build", "--build-arg", $"VERSION={tag[1..]}", "--tag", name, ".");
        Run("docker", "run", "--rm", "--memory", "256m", "--cpus", "1", name, "list");
        Console.WriteLine(name);
    }

    internal string Next()
    {
        RequireHistory();
        var latest = Versions("--merged", "HEAD").Max();
        var range = latest is null ? "HEAD" : $"refs/tags/v{latest}..HEAD";
        var messages = Git("log", "--format=%B%x00", range);
        var kinds = messages.Split('\0').Select(message => Kind(message.TrimStart())).ToHashSet(StringComparer.Ordinal);
        var current = latest ?? new Version(0, 0, 0);
        if (kinds.Contains("major"))
        {
            return $"v{checked(current.Major + 1)}.0.0";
        }
        if (kinds.Contains("feat"))
        {
            return $"v{current.Major}.{checked(current.Minor + 1)}.0";
        }
        return messages.Length == 0 ? $"v{current}" : Increment(current);
    }

    private static string Increment(Version version) =>
        $"v{version.Major}.{version.Minor}.{checked(version.Build + 1)}";

    private void RequireHistory()
    {
        if (Git("rev-parse", "--is-shallow-repository") != "false")
        {
            throw new InvalidOperationException("Fetch complete history and tags first.");
        }
    }

    internal string Patch(string commit, string from)
    {
        RequireHistory();
        var version = Parse(from) ?? throw new InvalidOperationException("Expected vX.Y.Z.");
        var latest = Versions().Where(item => item.Major == version.Major && item.Minor == version.Minor).Max();
        if (version != latest || commit.Length is < 7 or > 64 || !commit.All(char.IsAsciiHexDigit))
        {
            throw new InvalidOperationException("Supply the latest tag on the line and a commit SHA.");
        }
        var fix = Git("rev-parse", "--verify", $"{commit}^{{commit}}");
        Git("merge-base", "--is-ancestor", fix, "refs/heads/develop");
        if (Kind(Git("log", "-1", "--format=%B", fix)) != "fix")
        {
            throw new InvalidOperationException("Only nonbreaking fix commits qualify.");
        }
        var tag = Increment(version);
        var start = Git("rev-parse", "--verify", $"refs/tags/{from}^{{commit}}");
        var result = TestPatch(start, fix);
        Git("tag", tag, result);
        return tag;
    }

    private string TestPatch(string start, string fix)
    {
        var folder = Directory.CreateTempSubdirectory("Patch check ");
        try
        {
            Git("worktree", "add", "--detach", folder.FullName, start);
            try
            {
                var patch = new Repository(folder.FullName);
                patch.Git("cherry-pick", "-x", fix);
                var result = patch.Git("rev-parse", "HEAD");
                patch.Run("dotnet", "restore", "--locked-mode");
                patch.Run("dotnet", "build", "--no-restore", "--disable-build-servers");
                patch.Run("dotnet", "run", "--no-build", "--project", Path.Combine("tests", "Larasharp.Tests"));
                return result;
            }
            finally
            {
                Git("worktree", "remove", "--force", folder.FullName);
            }
        }
        finally
        {
            if (Directory.Exists(folder.FullName))
            {
                folder.Delete(true);
            }
        }
    }

    internal string Git(params string[] args) => Run("git", args);

    private string Run(string command, params string[] args)
    {
        var info = new ProcessStartInfo(command) { WorkingDirectory = root, RedirectStandardOutput = true };
        foreach (var key in info.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            info.Environment.Remove(key);
        }
        foreach (var argument in args)
        {
            info.ArgumentList.Add(argument);
        }
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Cannot launch process.");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{command} {args[0]} failed ({process.ExitCode}). {output}");
        }
        return output.TrimEnd();
    }
}
