using System.Globalization;

namespace Larasharp.Framework.Console.IO;

/// <summary>Renders deterministic ASCII progress updates to a <see cref="TextWriter"/>.</summary>
public sealed class ConsoleProgressBar
{
    private readonly TextWriter writer;
    private readonly int width;

    /// <summary>Initializes a new instance of the <see cref="ConsoleProgressBar"/> class.</summary>
    public ConsoleProgressBar(TextWriter writer, int total, int width = 20)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        this.writer = writer;
        Total = total;
        this.width = width;
    }

    /// <summary>Gets the total number of steps.</summary>
    public int Total { get; }

    /// <summary>Gets the number of completed steps.</summary>
    public int Current { get; private set; }

    /// <summary>Advances progress by <paramref name="step"/> and writes a progress line.</summary>
    public void Advance(int step = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(step);
        Current = Total == 0 ? 0 : Math.Min(Total, Current + step);
        Render();
    }

    /// <summary>Completes the progress bar at 100% and writes the final line.</summary>
    public void Finish()
    {
        Current = Total;
        Render();
    }

    private void Render()
    {
        var ratio = Total == 0 ? 1.0 : (double)Current / Total;
        var filled = (int)Math.Round(ratio * width, MidpointRounding.AwayFromZero);
        var percent = (int)Math.Round(ratio * 100, MidpointRounding.AwayFromZero);
        var bar = new string('#', filled) + new string('-', width - filled);
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{bar}] {Current}/{Total} ({percent}%)"));
    }
}
