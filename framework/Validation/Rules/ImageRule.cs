namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>Rule.Image()</c> upload constraints.</summary>
public sealed class ImageRule() : FileRule("image")
{
    /// <summary>When true, permits SVG images in addition to raster image formats.</summary>
    public bool AllowSvg { get; private set; }

    /// <summary>Permits SVG uploads in addition to raster images.</summary>
    public ImageRule AllowSvgFiles(bool allow = true)
    {
        AllowSvg = allow;
        return this;
    }

    /// <summary>Restricts uploaded images to the specified MIME types or extension aliases.</summary>
    public new ImageRule Types(params string[] types)
    {
        base.Types(types);
        return this;
    }

    /// <summary>Restricts uploaded images to the specified file extensions.</summary>
    public new ImageRule Extensions(params string[] extensions)
    {
        base.Extensions(extensions);
        return this;
    }

    /// <summary>Sets the minimum allowed image size in kilobytes.</summary>
    public new ImageRule Min(long kilobytes)
    {
        base.Min(kilobytes);
        return this;
    }

    /// <summary>Sets the maximum allowed image size in kilobytes.</summary>
    public new ImageRule Max(long kilobytes)
    {
        base.Max(kilobytes);
        return this;
    }

    /// <summary>Sets an exact required image size in kilobytes.</summary>
    public new ImageRule Size(long kilobytes)
    {
        base.Size(kilobytes);
        return this;
    }

    /// <summary>Sets an inclusive allowed image size range in kilobytes.</summary>
    public new ImageRule Between(long minKilobytes, long maxKilobytes)
    {
        base.Between(minKilobytes, maxKilobytes);
        return this;
    }

    /// <summary>Applies image dimension constraints via a builder callback.</summary>
    public new ImageRule Dimensions(Action<DimensionsRule> configure)
    {
        base.Dimensions(configure);
        return this;
    }

    /// <summary>Applies pre-built image dimension constraints.</summary>
    public new ImageRule Dimensions(DimensionsRule dimensions)
    {
        base.Dimensions(dimensions);
        return this;
    }

    /// <summary>Requires the image file contents to be valid in the specified character encoding.</summary>
    public new ImageRule Encoding(string encoding)
    {
        base.Encoding(encoding);
        return this;
    }
}
