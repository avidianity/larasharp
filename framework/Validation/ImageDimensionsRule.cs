namespace Larasharp.Framework.Validation;

/// <summary>Fluent constraints for Laravel-style <c>dimensions</c> image validation.</summary>
public sealed class ImageDimensionsRule
{
    private const double RatioTolerance = 0.001;

    /// <summary>Exact required width in pixels.</summary>
    public int? ExactWidth { get; private set; }

    /// <summary>Exact required height in pixels.</summary>
    public int? ExactHeight { get; private set; }

    /// <summary>Minimum width in pixels.</summary>
    public int? MinimumWidth { get; private set; }

    /// <summary>Maximum width in pixels.</summary>
    public int? MaximumWidth { get; private set; }

    /// <summary>Minimum height in pixels.</summary>
    public int? MinimumHeight { get; private set; }

    /// <summary>Maximum height in pixels.</summary>
    public int? MaximumHeight { get; private set; }

    /// <summary>Expected width-to-height aspect ratio.</summary>
    public double? AspectRatio { get; private set; }

    /// <summary>Requires an exact image width in pixels.</summary>
    public ImageDimensionsRule Width(int pixels) => SetPositive(pixels, value => ExactWidth = value);

    /// <summary>Requires an exact image height in pixels.</summary>
    public ImageDimensionsRule Height(int pixels) => SetPositive(pixels, value => ExactHeight = value);

    /// <summary>Requires at least <paramref name="pixels"/> width.</summary>
    public ImageDimensionsRule MinWidth(int pixels) => SetPositive(pixels, value => MinimumWidth = value);

    /// <summary>Requires at most <paramref name="pixels"/> width.</summary>
    public ImageDimensionsRule MaxWidth(int pixels) => SetPositive(pixels, value => MaximumWidth = value);

    /// <summary>Requires at least <paramref name="pixels"/> height.</summary>
    public ImageDimensionsRule MinHeight(int pixels) => SetPositive(pixels, value => MinimumHeight = value);

    /// <summary>Requires at most <paramref name="pixels"/> height.</summary>
    public ImageDimensionsRule MaxHeight(int pixels) => SetPositive(pixels, value => MaximumHeight = value);

    /// <summary>Requires width/height to match <paramref name="ratio"/> within 0.001 tolerance.</summary>
    public ImageDimensionsRule Ratio(double ratio)
    {
        if (double.IsNaN(ratio) || double.IsInfinity(ratio) || ratio <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ratio), ratio, "Aspect ratio must be a positive finite number.");
        }

        AspectRatio = ratio;
        return this;
    }

    internal bool Matches(int width, int height) =>
        width > 0
        && height > 0
        && MatchesAxis(width, ExactWidth, MinimumWidth, MaximumWidth)
        && MatchesAxis(height, ExactHeight, MinimumHeight, MaximumHeight)
        && MatchesRatio(width, height);

    private ImageDimensionsRule SetPositive(int pixels, Action<int> assign)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        assign(pixels);
        return this;
    }

    private static bool MatchesAxis(int actual, int? exact, int? min, int? max) =>
        (!exact.HasValue || actual == exact.Value)
        && (!min.HasValue || actual >= min.Value)
        && (!max.HasValue || actual <= max.Value);

    private bool MatchesRatio(int width, int height) =>
        AspectRatio is not { } ratio || Math.Abs(((double)width / height) - ratio) <= RatioTolerance;
}
