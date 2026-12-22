using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Console.IO;

/// <summary>Provides testable interactive console prompts backed by injectable <see cref="TextReader"/> and <see cref="TextWriter"/>.</summary>
public sealed class ConsoleInput
{
    private readonly TextReader reader;
    private readonly TextWriter writer;
    private readonly Func<string?>? secretReader;

    /// <summary>Initializes a new instance of the <see cref="ConsoleInput"/> class.</summary>
    public ConsoleInput(TextReader reader, TextWriter writer, bool interactive = true, Func<string?>? secretReader = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        this.reader = reader;
        this.writer = writer;
        Interactive = interactive;
        this.secretReader = secretReader;
    }

    /// <summary>Gets a value indicating whether prompts read from <see cref="TextReader"/> or immediately return defaults.</summary>
    public bool Interactive { get; }

    /// <summary>Prompts for a text answer, falling back to <paramref name="defaultValue"/> when empty or non-interactive.</summary>
    public string Ask(string question, string? defaultValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        if (!Interactive)
            return defaultValue ?? string.Empty;
        writer.WriteLine(defaultValue is null ? $"{question}:" : $"{question} [{defaultValue}]:");
        var answer = reader.ReadLine();
        return string.IsNullOrEmpty(answer) ? defaultValue ?? string.Empty : answer;
    }

    /// <summary>Prompts for a yes/no confirmation.</summary>
    public bool Confirm(string question, bool defaultValue = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        if (!Interactive)
            return defaultValue;
        var label = defaultValue ? "yes" : "no";
        while (true)
        {
            writer.WriteLine($"{question} (yes/no) [{label}]:");
            var line = reader.ReadLine();
            if (string.IsNullOrWhiteSpace(line))
                return defaultValue;
            if (TryParseBoolean(line.Trim(), out var parsed))
                return parsed;
            writer.WriteLine("Please answer yes or no.");
        }
    }

    /// <summary>Prompts the user to select an item from <paramref name="choices"/> by index or value.</summary>
    public string Choice(string question, IReadOnlyList<string> choices, int? defaultIndex = null)
    {
        ValidateChoices(question, choices, defaultIndex);
        if (!Interactive)
            return FallbackChoice(choices, defaultIndex, $"No default choice configured for '{question}'.");
        while (true)
        {
            WriteChoices(question, choices, defaultIndex);
            var line = reader.ReadLine();
            if (line is null)
                return FallbackChoice(choices, defaultIndex, $"No choice provided for '{question}'.");
            if (TryResolveChoice(line.Trim(), choices, defaultIndex, out var selected))
                return selected;
            writer.WriteLine($"Invalid choice '{line}'.");
        }
    }

    private static void ValidateChoices(string question, IReadOnlyList<string> choices, int? defaultIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentNullException.ThrowIfNull(choices);
        if (choices.Count == 0)
            throw new ArgumentException("At least one choice is required.", nameof(choices));
        if (defaultIndex is { } index && (index < 0 || index >= choices.Count))
            throw new ArgumentOutOfRangeException(nameof(defaultIndex));
    }

    private static string FallbackChoice(IReadOnlyList<string> choices, int? defaultIndex, string errorMessage) =>
        defaultIndex is { } index ? choices[index] : throw new InvalidDataException(errorMessage);

    /// <summary>Prompts for a secret value without echoing plaintext when attached to an interactive terminal.</summary>
    public string Secret(string question)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        if (!Interactive)
            return string.Empty;
        writer.WriteLine($"{question}:");
        var value = secretReader is not null
            ? secretReader()
            : ShouldReadMaskedFromConsole()
                ? ReadMaskedSecret(static () => System.Console.ReadKey(intercept: true), writer)
                : reader.ReadLine();
        return value ?? string.Empty;
    }

    private bool ShouldReadMaskedFromConsole() =>
        ReferenceEquals(reader, System.Console.In) && !System.Console.IsInputRedirected;

    internal static string ReadMaskedSecret(Func<ConsoleKeyInfo> readKey, TextWriter output)
    {
        var buffer = new StringBuilder();
        while (true)
        {
            var key = readKey();
            if (key.Key is ConsoleKey.Enter)
            {
                output.WriteLine();
                return buffer.ToString();
            }
            if (key.Key is ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                    buffer.Length--;
                continue;
            }
            if (key.KeyChar != '\0' && !char.IsControl(key.KeyChar))
                buffer.Append(key.KeyChar);
        }
    }

    private void WriteChoices(string question, IReadOnlyList<string> choices, int? defaultIndex)
    {
        var suffix = defaultIndex is { } index ? $" [{choices[index]}]" : string.Empty;
        writer.WriteLine($"{question}{suffix}:");
        for (var i = 0; i < choices.Count; i++)
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  [{i}] {choices[i]}"));
    }

    private static bool TryResolveChoice(string input, IReadOnlyList<string> choices, int? defaultIndex, out string selected)
    {
        if (input.Length == 0)
        {
            if (defaultIndex is { } index)
            {
                selected = choices[index];
                return true;
            }
            selected = string.Empty;
            return false;
        }
        if (int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0 && parsed < choices.Count)
        {
            selected = choices[parsed];
            return true;
        }
        var match = choices.FirstOrDefault(choice => string.Equals(choice, input, StringComparison.OrdinalIgnoreCase));
        selected = match ?? string.Empty;
        return match is not null;
    }

    private static bool TryParseBoolean(string value, out bool result)
    {
        if (value.Equals("y", StringComparison.OrdinalIgnoreCase)
            || value.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || value.Equals("1", StringComparison.Ordinal))
        {
            result = true;
            return true;
        }
        if (value.Equals("n", StringComparison.OrdinalIgnoreCase)
            || value.Equals("no", StringComparison.OrdinalIgnoreCase)
            || value.Equals("false", StringComparison.OrdinalIgnoreCase)
            || value.Equals("0", StringComparison.Ordinal))
        {
            result = false;
            return true;
        }
        result = false;
        return false;
    }
}
