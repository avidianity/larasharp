namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>Rule.File()</c> upload constraints (sizes in kilobytes).</summary>
public class FileRule(string name = "file") : RuleDescriptor(name)
{
    private const long BytesPerKilobyte = 1024L;
    private readonly List<string> allowedTypes = [];
    private readonly List<string> allowedExtensions = [];

    /// <summary>Allowed MIME types or extension aliases configured via <see cref="Types"/>.</summary>
    public IReadOnlyList<string> AllowedTypes => allowedTypes;

    /// <summary>Allowed file extensions configured via <see cref="Extensions"/>.</summary>
    public IReadOnlyList<string> AllowedExtensions => allowedExtensions;

    /// <summary>Minimum allowed file size in bytes.</summary>
    public long? MinBytes { get; private set; }

    /// <summary>Maximum allowed file size in bytes.</summary>
    public long? MaxBytes { get; private set; }

    /// <summary>Exact required file size in bytes.</summary>
    public long? ExactBytes { get; private set; }

    /// <summary>Optional image dimension constraints.</summary>
    public DimensionsRule? ImageDimensions { get; private set; }

    /// <summary>Optional required text encoding name (for example <c>utf-8</c>).</summary>
    public string? RequiredEncoding { get; private set; }

    /// <summary>Restricts uploaded files to the specified MIME types or extension aliases.</summary>
    public FileRule Types(params string[] types)
    {
        ArgumentNullException.ThrowIfNull(types);
        allowedTypes.AddRange(types.Where(static t => !string.IsNullOrWhiteSpace(t)));
        return this;
    }

    /// <summary>Restricts uploaded files to the specified file extensions.</summary>
    public FileRule Extensions(params string[] extensions)
    {
        ArgumentNullException.ThrowIfNull(extensions);
        allowedExtensions.AddRange(extensions.Where(static e => !string.IsNullOrWhiteSpace(e)));
        return this;
    }

    /// <summary>Sets the minimum allowed file size in kilobytes.</summary>
    public FileRule Min(long kilobytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(kilobytes);
        MinBytes = checked(kilobytes * BytesPerKilobyte);
        return this;
    }

    /// <summary>Sets the maximum allowed file size in kilobytes.</summary>
    public FileRule Max(long kilobytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(kilobytes);
        MaxBytes = checked(kilobytes * BytesPerKilobyte);
        return this;
    }

    /// <summary>Sets an exact required file size in kilobytes.</summary>
    public FileRule Size(long kilobytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(kilobytes);
        ExactBytes = checked(kilobytes * BytesPerKilobyte);
        return this;
    }

    /// <summary>Sets an inclusive allowed file size range in kilobytes.</summary>
    public FileRule Between(long minKilobytes, long maxKilobytes) => Min(minKilobytes).Max(maxKilobytes);

    /// <summary>Applies image dimension constraints via a builder callback.</summary>
    public FileRule Dimensions(Action<DimensionsRule> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var dimensions = ImageDimensions ?? new DimensionsRule();
        configure(dimensions);
        ImageDimensions = dimensions;
        return this;
    }

    /// <summary>Applies pre-built image dimension constraints.</summary>
    public FileRule Dimensions(DimensionsRule dimensions)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        ImageDimensions = dimensions;
        return this;
    }

    /// <summary>Requires the file contents to be valid in the specified character encoding.</summary>
    public FileRule Encoding(string encoding)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encoding);
        RequiredEncoding = encoding;
        return this;
    }
}
