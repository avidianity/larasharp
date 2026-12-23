namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>Rule.Dimensions()</c> image dimension constraints.</summary>
public sealed class DimensionsRule() : RuleDescriptor("dimensions")
{
    private readonly Dictionary<string, double> constraints = new(StringComparer.Ordinal);

    /// <summary>Exact required width in pixels.</summary>
    public int? ExactWidth => GetInt("width");

    /// <summary>Exact required height in pixels.</summary>
    public int? ExactHeight => GetInt("height");

    /// <summary>Minimum required width in pixels.</summary>
    public int? MinimumWidth => GetInt("min_width");

    /// <summary>Maximum allowed width in pixels.</summary>
    public int? MaximumWidth => GetInt("max_width");

    /// <summary>Minimum required height in pixels.</summary>
    public int? MinimumHeight => GetInt("min_height");

    /// <summary>Maximum allowed height in pixels.</summary>
    public int? MaximumHeight => GetInt("max_height");

    /// <summary>Expected width-to-height aspect ratio.</summary>
    public double? AspectRatio => constraints.TryGetValue("ratio", out var ratio) ? ratio : null;

    /// <summary>Requires an exact image width in pixels.</summary>
    public DimensionsRule Width(int pixels) => SetPixels("width", pixels);

    /// <summary>Requires an exact image height in pixels.</summary>
    public DimensionsRule Height(int pixels) => SetPixels("height", pixels);

    /// <summary>Requires at least <paramref name="pixels"/> width.</summary>
    public DimensionsRule MinWidth(int pixels) => SetPixels("min_width", pixels);

    /// <summary>Requires at most <paramref name="pixels"/> width.</summary>
    public DimensionsRule MaxWidth(int pixels) => SetPixels("max_width", pixels);

    /// <summary>Requires at least <paramref name="pixels"/> height.</summary>
    public DimensionsRule MinHeight(int pixels) => SetPixels("min_height", pixels);

    /// <summary>Requires at most <paramref name="pixels"/> height.</summary>
    public DimensionsRule MaxHeight(int pixels) => SetPixels("max_height", pixels);

    /// <summary>Requires width/height to match <paramref name="ratio"/>.</summary>
    public DimensionsRule Ratio(double ratio)
    {
        if (!double.IsFinite(ratio) || ratio <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ratio), ratio, "Aspect ratio must be a positive finite number.");
        }

        constraints["ratio"] = ratio;
        return this;
    }

    private DimensionsRule SetPixels(string key, int pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        constraints[key] = pixels;
        return this;
    }

    private int? GetInt(string key) => constraints.TryGetValue(key, out var value) ? (int)value : null;
}
