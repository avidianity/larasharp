internal static class Checks
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("Release checks ");
        try
        {
            CheckRepository(directory.FullName);
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                foreach (var file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    file.IsReadOnly = false;
                }
            }
            directory.Delete(true);
        }
    }

    private static void CheckRepository(string root)
    {
        var repo = new Repository(root);
        repo.Git("init", "-b", "develop");
        repo.Git("config", "user.name", "Release Test");
        repo.Git("config", "user.email", "test@example.invalid");
        repo.Git("config", "commit.gpgSign", "false");
        repo.Git("config", "tag.gpgSign", "false");
        var tests = Directory.CreateDirectory(Path.Combine(root, "tests", "Larasharp.Tests"));
        File.WriteAllText(Path.Combine(root, "Sample.slnx"),
            """<Solution><Project Path="tests/Larasharp.Tests/Test.csproj" /></Solution>""");
        File.WriteAllText(Path.Combine(tests.FullName, "Test.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <OutputType>Exe</OutputType>
              </PropertyGroup>
            </Project>
            """);
        var program = Path.Combine(tests.FullName, "Program.cs");
        void Commit(string message, string source)
        {
            File.WriteAllText(program, source);
            repo.Git("add", ".");
            repo.Git("commit", "-m", message);
        }

        Commit("feat: initial", "return 0;");
        Equal("v0.1.0", repo.Next());
        repo.Git("tag", "v1.2.3");
        Equal("v1.2.3", repo.Next());
        var original = repo.Git("worktree", "list", "--porcelain").Split('\n')[0];
        Commit("fix: fails tests", "return 1;");
        Equal("v1.2.4", repo.Next());
        var failed = repo.Git("rev-parse", "HEAD");
        Reject(() => repo.Patch(failed, "v1.2.3"), "dotnet run failed");
        Equal("v1.2.3", repo.Git("tag"));
        repo.Git("switch", "-c", "candidate", "v1.2.3");
        Commit("fix(parser): accept input", "return 0; // fixed");
        var fix = repo.Git("rev-parse", "HEAD");
        Reject(() => repo.Patch(fix, "v1.2.3"), "git merge-base failed");
        repo.Git("branch", "-f", "develop", fix);
        Equal("v1.2.4", repo.Patch(fix, "v1.2.3"));
        Reject(() => repo.Patch(fix, "v1.2.3"), "Supply the latest tag");
        Equal(repo.Git("rev-parse", "v1.2.3"), repo.Git("rev-parse", "v1.2.4^"));
        Equal(repo.Git("rev-parse", "HEAD^{tree}"), repo.Git("rev-parse", "v1.2.4^{tree}"));
        Equal(fix, repo.Git("rev-parse", "HEAD"));
        Equal(original, repo.Git("worktree", "list", "--porcelain").Split('\n').Single(line =>
            line.StartsWith("worktree ", StringComparison.Ordinal)));
        Commit("feat: option", "return 2;");
        Equal("v1.3.0", repo.Next());
        Commit("feat!: remove option", "return 3;");
        Equal("v2.0.0", repo.Next());
    }

    private static void Equal(string expected, string actual)
    {
        if (expected != actual)
        {
            throw new InvalidDataException($"Expected {expected}, received {actual}.");
        }
    }

    private static void Reject(Action action, string reason)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException error) when (error.Message.StartsWith(reason, StringComparison.Ordinal))
        {
            return;
        }
        throw new InvalidDataException("Expected rejection.");
    }
}
