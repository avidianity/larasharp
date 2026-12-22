namespace Larasharp.Framework.Console.IO;

/// <summary>Provides Laravel-style formatted output, tables, and progress bars over <see cref="TextWriter"/> streams.</summary>
public sealed class ConsoleOutput
{
    /// <summary>Initializes a new instance of the <see cref="ConsoleOutput"/> class.</summary>
    public ConsoleOutput(TextWriter writer, TextWriter? errorWriter = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Writer = writer;
        ErrorWriter = errorWriter ?? writer;
    }

    /// <summary>Gets the standard output writer.</summary>
    public TextWriter Writer { get; }

    /// <summary>Gets the error output writer.</summary>
    public TextWriter ErrorWriter { get; }

    /// <summary>Writes a plain line.</summary>
    public void Line(string message) => Writer.WriteLine(message);

    /// <summary>Writes an informational message.</summary>
    public void Info(string message) => Writer.WriteLine($"[INFO] {message}");

    /// <summary>Writes a comment message.</summary>
    public void Comment(string message) => Writer.WriteLine($"[COMMENT] {message}");

    /// <summary>Writes a question message.</summary>
    public void Question(string message) => Writer.WriteLine($"[QUESTION] {message}");

    /// <summary>Writes a warning message.</summary>
    public void Warn(string message) => Writer.WriteLine($"[WARN] {message}");

    /// <summary>Writes an error message to <see cref="ErrorWriter"/>.</summary>
    public void Error(string message) => ErrorWriter.WriteLine($"[ERROR] {message}");

    /// <summary>Writes one or more blank lines.</summary>
    public void NewLine(int count = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        for (var i = 0; i < count; i++)
            Writer.WriteLine();
    }

    /// <summary>Renders an aligned ASCII table with headers and rows.</summary>
    public void Table(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);
        if (headers.Count == 0)
            throw new ArgumentException("Table requires at least one header column.", nameof(headers));
        var materialized = rows.ToList();
        var widths = ComputeWidths(headers, materialized);
        var border = FormatBorder(widths);
        Writer.WriteLine(border);
        Writer.WriteLine(FormatRow(headers, widths));
        Writer.WriteLine(border);
        foreach (var row in materialized)
            Writer.WriteLine(FormatRow(row, widths));
        Writer.WriteLine(border);
    }

    /// <summary>Creates a progress bar bound to this output writer.</summary>
    public ConsoleProgressBar CreateProgressBar(int total, int width = 20) => new(Writer, total, width);

    /// <summary>Iterates <paramref name="items"/> while advancing a progress bar for each processed item.</summary>
    public async Task WithProgressBarAsync<T>(
        IReadOnlyCollection<T> items,
        Func<T, CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(action);
        var bar = CreateProgressBar(items.Count);
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await action(item, cancellationToken).ConfigureAwait(false);
            bar.Advance();
        }
        if (items.Count == 0)
            bar.Finish();
    }

    private static int[] ComputeWidths(IReadOnlyList<string> headers, List<IReadOnlyList<string>> rows)
    {
        var widths = new int[headers.Count];
        for (var column = 0; column < headers.Count; column++)
            widths[column] = headers[column].Length;
        foreach (var row in rows)
        {
            var limit = Math.Min(row.Count, widths.Length);
            for (var column = 0; column < limit; column++)
                widths[column] = Math.Max(widths[column], (row[column] ?? string.Empty).Length);
        }
        return widths;
    }

    private static string FormatBorder(int[] widths) =>
        "+" + string.Join('+', widths.Select(width => new string('-', width + 2))) + "+";

    private static string FormatRow(IReadOnlyList<string> cells, int[] widths)
    {
        var parts = new string[widths.Length];
        for (var column = 0; column < widths.Length; column++)
        {
            var cell = column < cells.Count ? cells[column] ?? string.Empty : string.Empty;
            parts[column] = " " + cell.PadRight(widths[column]) + " ";
        }
        return "|" + string.Join('|', parts) + "|";
    }
}
