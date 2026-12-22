using System.Diagnostics;
using System.Text;

namespace Larasharp.Framework.Process;

internal static class ProcessStartInfoBuilder
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static ProcessStartInfo Build(PendingProcess process) =>
        Build(process, OperatingSystem.IsWindows());

    internal static ProcessStartInfo Build(PendingProcess process, bool isWindows)
    {
        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };

        ConfigureExecutable(startInfo, process, isWindows);

        if (process.WorkingDirectory is not null)
            startInfo.WorkingDirectory = process.WorkingDirectory;

        foreach (var (key, value) in process.Environment)
        {
            if (value is null)
                startInfo.Environment.Remove(key);
            else
                startInfo.Environment[key] = value;
        }

        return startInfo;
    }

    public static string FormatDisplayCommand(string fileName, IReadOnlyList<string> arguments)
    {
        if (arguments.Count == 0)
            return QuoteIfNeeded(fileName);

        var builder = new StringBuilder(QuoteIfNeeded(fileName));
        foreach (var argument in arguments)
        {
            builder.Append(' ');
            builder.Append(QuoteIfNeeded(argument));
        }

        return builder.ToString();
    }

    public static string ExtractExecutableName(PendingProcess process)
    {
        if (process.FileName is not null)
            return NormalizeExecutableName(process.FileName);

        if (process.CommandLine is null)
            return "unknown";

        var token = ExtractFirstCommandToken(process.CommandLine);
        return NormalizeExecutableName(token);
    }

    private static void ConfigureExecutable(ProcessStartInfo startInfo, PendingProcess process, bool isWindows)
    {
        if (process.FileName is not null)
        {
            startInfo.FileName = process.FileName;
            foreach (var argument in process.Arguments)
                startInfo.ArgumentList.Add(argument);
            return;
        }

        if (process.CommandLine is null)
            throw new InvalidOperationException("No command or executable has been specified.");

        if (isWindows)
        {
            startInfo.FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
            startInfo.Arguments = $"/d /s /c \"{process.CommandLine}\"";
            return;
        }

        startInfo.FileName = "/bin/sh";
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(process.CommandLine);
    }

    private static string QuoteIfNeeded(string value)
    {
        if (value.Length == 0)
            return "\"\"";

        var needsQuotes = false;
        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch) || ch == '"')
            {
                needsQuotes = true;
                break;
            }
        }

        if (!needsQuotes)
            return value;

        return $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }

    private static string ExtractFirstCommandToken(string commandLine)
    {
        var index = 0;
        while (index < commandLine.Length)
        {
            SkipWhitespace(commandLine, ref index);
            if (index >= commandLine.Length)
                break;

            var token = ReadToken(commandLine, ref index);
            if (!IsEnvironmentAssignment(token))
                return token;
        }

        return "unknown";
    }

    private static void SkipWhitespace(string text, ref int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
    }

    private static string ReadToken(string text, ref int index)
    {
        var quote = text[index] is '"' or '\'' ? text[index++] : '\0';
        var start = index;
        while (index < text.Length)
        {
            if (quote != '\0' && text[index] == quote)
            {
                var token = text[start..index];
                index++;
                return token;
            }

            if (quote == '\0' && char.IsWhiteSpace(text[index]))
                break;

            index++;
        }

        return text[start..index];
    }

    private static bool IsEnvironmentAssignment(string token)
    {
        var equalsIndex = token.IndexOf('=', StringComparison.Ordinal);
        if (equalsIndex <= 0)
            return false;

        for (var i = 0; i < equalsIndex; i++)
        {
            var ch = token[i];
            if (!(char.IsLetterOrDigit(ch) || ch == '_'))
                return false;
        }

        return true;
    }

    private static string NormalizeExecutableName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "unknown";

        var trimmed = raw.Trim().Trim('"', '\'');
        var separatorIndex = trimmed.LastIndexOfAny(['/', '\\']);
        var name = separatorIndex >= 0 ? trimmed[(separatorIndex + 1)..] : trimmed;
        return string.IsNullOrWhiteSpace(name) ? "unknown" : name;
    }
}
