using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Diagnostics;

namespace Larasharp.Tests.Unit.Database;

/// <summary>Compiles and launches a tiny cross-platform .NET child process holding a <see cref="FileShare.None"/> stream.</summary>
internal static class CrossProcessLockHelper
{
    private const string HelperSource = """
        using System;
        using System.IO;
        using System.Threading;

        var lockPath = args[0];
        var readyPath = args[1];
        var releasePath = args[2];
        var parent = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        using var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        File.WriteAllText(readyPath, "locked");
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!File.Exists(releasePath) && DateTime.UtcNow < deadline)
            Thread.Sleep(20);
        """;

    internal static System.Diagnostics.Process StartLockHolder(string workspaceRoot, string lockPath, string readyPath, string releasePath)
    {
        var dllPath = Path.Combine(workspaceRoot, "LockHolder.dll");
        var runtimeConfigPath = Path.Combine(workspaceRoot, "LockHolder.runtimeconfig.json");
        if (!File.Exists(dllPath))
            Compile(dllPath, runtimeConfigPath);

        return System.Diagnostics.Process.Start(new ProcessStartInfo("dotnet", [dllPath, lockPath, readyPath, releasePath])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;
    }

    private static void Compile(string dllPath, string runtimeConfigPath)
    {
        var references = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa
            ? tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(path => MetadataReference.CreateFromFile(path))
                .ToArray()
            : [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)];

        var compilation = CSharpCompilation.Create(
            "LockHolder",
            [CSharpSyntaxTree.ParseText(HelperSource)],
            references,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, concurrentBuild: false));

        var result = compilation.Emit(dllPath);
        if (!result.Success)
        {
            var errors = string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
            throw new InvalidOperationException($"Failed to compile LockHolder helper:{Environment.NewLine}{errors}");
        }

        var frameworkVersion = Environment.Version;
        var tfm = $"net{frameworkVersion.Major}.{frameworkVersion.Minor}";
        var runtimeVersion = $"{frameworkVersion.Major}.{frameworkVersion.Minor}.0";
        File.WriteAllText(runtimeConfigPath, $$"""
            {
              "runtimeOptions": {
                "tfm": "{{tfm}}",
                "rollForward": "Major",
                "framework": {
                  "name": "Microsoft.NETCore.App",
                  "version": "{{runtimeVersion}}"
                }
              }
            }
            """);
    }
}
