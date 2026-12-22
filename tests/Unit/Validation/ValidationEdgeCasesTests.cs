using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Support;
using Larasharp.Framework.Validation;
using System.Buffers.Binary;
using System.Collections;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

[Collection(PasswordRuleDefaultsGroup.Name)]
public sealed class ValidationEdgeCasesTests
{
    public ValidationEdgeCasesTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public void PresenceStateCoversNumericStringCollectionAndPatchFieldValues()
    {
        AssertObjectRule(r => r.Accepted(),
            [true, 1, 1L, "yes", "on", "true", "1", PatchFields.Set<object?>(1L)],
            [null, false, 0, 2L, "no", PatchFields.Unset<object?>(), PatchFields.Set<object?>("no")]);

        AssertObjectRule(r => r.Declined(),
            [false, 0, 0L, "no", "off", "false", "0", PatchFields.Set<object?>(0L)],
            [null, true, 1, 2L, "yes", PatchFields.Unset<object?>()]);

        AssertObjectRule(r => r.BooleanValue(),
            [null, true, false, 0, 1, 0L, 1L, "true", "false", "0", "1", PatchFields.Set<object?>(true), PatchFields.Unset<object?>()],
            [2, 2L, "yes", new object()]);

        AssertObjectRule(r => r.Filled(),
            [null, "ok", 42, new List<int> { 1 }, PatchFields.Unset<string?>(), PatchFields.Set<string?>("ok")],
            ["", "  ", Array.Empty<int>(), PatchFields.Set<string?>(null), PatchFields.Set<string?>("")]);

        var prohib = new InlineValidator<PatchProhibitBox>();
        prohib.RuleFor(x => x.Patch).ProhibitedIf(x => x.Block);
        prohib.RuleFor(x => x.Text).ProhibitedIf(x => x.Block);
        prohib.RuleFor(x => x.Primary).Prohibits(x => x.Secondary);
        Assert.True(prohib.Validate(new PatchProhibitBox(true, PatchFields.Unset<string?>(), "", null, "filled")).IsValid);
        Assert.False(prohib.Validate(new PatchProhibitBox(true, PatchFields.Set<string?>("x"), "x", "a", "b")).IsValid);

        var inactive = new InlineValidator<PresenceToggleBox>();
        inactive.RuleFor(x => x.Value).RequiredIf(x => x.Active).PresentIf(x => x.Active).MissingIf(x => x.Active);
        Assert.True(inactive.Validate(new PresenceToggleBox(false, null)).IsValid);
        Assert.True(inactive.Validate(new PresenceToggleBox(false, "present")).IsValid);
    }

    [Fact]
    public void ImageHeaderAndDimensionsHandleCorruptTruncatedAndBoundaryImages()
    {
        var raster = new InlineValidator<FileBox>();
        raster.RuleFor(x => x.File).ImageFile();
        var withSvg = new InlineValidator<FileBox>();
        withSvg.RuleFor(x => x.File).ImageFile(allowSvg: true);

        byte[][] corruptPayloads =
        [
            [],
            [0x89, 0x50, 0x4E, 0x47], // truncated PNG
            MakeZeroPng(),
            "GIF89a\x00\x00"u8.ToArray(), // truncated GIF
            "BM\x00\x00"u8.ToArray(), // truncated BMP
            MakeBmpWithRawHeight(100, int.MinValue), // int.MinValue height must not throw OverflowException
            MakeWebp("ANIM", 20, 0x00), // unknown WebP chunk
            MakeWebp("VP8 ", 23, 0x00), // invalid VP8 sync
            MakeWebp("VP8L", 20, 0x00), // invalid VP8L signature
            "<?xml version='1.0'?><html/>"u8.ToArray(),
            [0xFF, 0xD8, 0x41, 0x42], // arbitrary bytes after FF D8
            [0xFF, 0xD8, 0xFF, 0xD9], // empty SOI+EOI without frame
            [0xFF, 0xD8, 0xFF, 0x00, 0x00, 0x00], // invalid stuffed 0x00 marker
            [0xFF, 0xD8, 0xFF, 0xFF, 0xD0, 0xFF, 0xE0, 0x00, 0x01], // invalid segment length < 2
            [0xFF, 0xD8, 0xFF, 0xE0], // truncated marker length
            [0xFF, 0xD8, 0xFF, 0xFF], // trailing FF with no marker
            [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x04, 0x08, 0x00], // truncated SOF segment
        ];
        Assert.All(corruptPayloads, bytes => Assert.False(withSvg.Validate(new FileBox(MakeFile("bad.bin", "application/octet-stream", bytes))).IsValid));

        // Short-read stream (declared length > readable bytes) with valid JPEG payload.
        var validJpegBytes = MakeJpegWithRst(16, 16);
        var shortStream = new FormFile(new MemoryStream(validJpegBytes), 0, 100, "file", "short.jpg")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/jpeg",
        };
        Assert.True(raster.Validate(new FileBox(shortStream)).IsValid);

        // Large valid JPEG (>64KB APP1 EXIF before SOF) passes ImageFile and fails ImageDimensions.
        var largeExifJpeg = new byte[70_000];
        largeExifJpeg[0] = 0xFF;
        largeExifJpeg[1] = 0xD8;
        largeExifJpeg[2] = 0xFF;
        largeExifJpeg[3] = 0xE1;
        BinaryPrimitives.WriteUInt16BigEndian(largeExifJpeg.AsSpan(4, 2), 65_535);
        var largeExifFile = MakeFile("exif.jpg", "image/jpeg", largeExifJpeg);
        Assert.True(raster.Validate(new FileBox(largeExifFile)).IsValid);
        Assert.False(ValidateDimensions(largeExifFile, d => d.MinWidth(10)));

        // AVIF avis sequence brand
        var avis = new byte[16];
        "ftypavis"u8.CopyTo(avis.AsSpan(4));
        var avisFile = MakeFile("anim.avif", "image/avif", avis);
        Assert.True(raster.Validate(new FileBox(avisFile)).IsValid);

        // Dimensions: zero-dimension image + individual axis/ratio failures
        Assert.False(ValidateDimensions(avisFile, d => d.MinWidth(10)));
        var png100x50 = MakePng(100, 50);
        Assert.False(ValidateDimensions(png100x50, d => d.Width(200)));
        Assert.False(ValidateDimensions(png100x50, d => d.Height(200)));
        Assert.False(ValidateDimensions(png100x50, d => d.MinWidth(200)));
        Assert.False(ValidateDimensions(png100x50, d => d.MaxWidth(50)));
        Assert.False(ValidateDimensions(png100x50, d => d.MinHeight(100)));
        Assert.False(ValidateDimensions(png100x50, d => d.MaxHeight(25)));
        Assert.False(ValidateDimensions(png100x50, d => d.Ratio(1.0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageDimensionsRule().Ratio(double.PositiveInfinity));

        // MIME edge cases: unknown extension alias fallback, empty content type, null file
        var mimeValidator = new InlineValidator<FileBox>();
        mimeValidator.RuleFor(x => x.File).Mimes("custom");
        Assert.True(mimeValidator.Validate(new FileBox(null)).IsValid);
        Assert.True(mimeValidator.Validate(new FileBox(MakeFile("a.custom", "application/custom", [1, 2]))).IsValid);
        Assert.False(mimeValidator.Validate(new FileBox(MakeFile("a.custom", "", [1, 2]))).IsValid);
    }

    [Fact]
    public void NumericDecimalAndDigitValidatorsCoverAllTypesAndNulls()
    {
        AssertObjectRule(r => r.MultipleOf(2.5m),
            [null, 5m, 7.5m, 5, 10L, 5.0d, 5.0f, 7.5f],
            [3m, 3, 3L, 3.1d, 3.1f, double.NaN, double.PositiveInfinity, double.MaxValue, double.MinValue, 1e30d, float.NaN, float.PositiveInfinity, float.MaxValue, float.MinValue, "5"]);

        AssertObjectRule(r => r.Digits(3),
            [null, 123, 123L, "007"],
            [-123, -123L, "", "12a", 123.0m]);

        AssertObjectRule(r => r.DecimalPlaces(0),
            [null, 42m, "42"],
            ["", "abc", 42, "42.1"]);

        var dec = new InlineValidator<ObjectBox>();
        Assert.Throws<ArgumentOutOfRangeException>(() => dec.RuleFor(x => x.Value).DecimalPlaces(-1));
    }

    [Fact]
    public async Task DateFormatCollectionDictionaryAndGuardsCoverEdgePaths()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        var dates = new InlineValidator<EdgeDateBox>();
        dates.RuleFor(x => x.Raw).ValidDate().DateFormat("yyyy-MM-dd");
        dates.RuleFor(x => x.Day).Date(d => d.After(x => x.NullDay).AfterOrEqual(x => x.RefDay).Before(x => x.RefEnd).BeforeOrEqual(x => x.RefEnd));
        dates.RuleFor(x => x.Offset).Date(d => d.Today(clock).After(new DateTimeOffset(2026, 6, 14, 0, 0, 0, TimeSpan.Zero)));
        dates.RuleFor(x => x.Utc).Date(d => d.Today(clock).Before(new DateTime(2026, 6, 16, 0, 0, 0, DateTimeKind.Utc)));

        var ct = TestContext.Current.CancellationToken;
        Assert.True((await dates.ValidateAsync(new EdgeDateBox(null, null, null, null, null, null, null), ct)).IsValid);
        var okDate = new EdgeDateBox(
            "2026-06-15",
            new DateOnly(2026, 6, 15),
            null,
            new DateOnly(2026, 6, 15),
            new DateOnly(2026, 6, 20),
            new DateTimeOffset(2026, 6, 15, 14, 30, 0, TimeSpan.Zero),
            new DateTime(2026, 6, 15, 18, 45, 0, DateTimeKind.Utc));
        Assert.True((await dates.ValidateAsync(okDate, ct)).IsValid);

        // Today() and *Today() compare calendar UTC dates and honor .WithMessage(...) and .WithErrorCode(...).
        var customDateValidator = new InlineValidator<EdgeDateBox>();
        customDateValidator.RuleFor(x => x.Offset)
            .Date(d => d.Today(clock).BeforeOrEqualToday(clock).AfterOrEqualToday(clock))
            .WithMessage("Offset must be on today's date.")
            .WithErrorCode("NOT_TODAY");
        Assert.True((await customDateValidator.ValidateAsync(okDate, ct)).IsValid);
        var customDateFail = await customDateValidator.ValidateAsync(
            okDate with { Offset = new DateTimeOffset(2026, 6, 14, 23, 59, 59, TimeSpan.Zero) }, ct);
        var dateFailure = Assert.Single(customDateFail.Errors);
        Assert.Equal("Offset must be on today's date.", dateFailure.ErrorMessage);
        Assert.Equal("NOT_TODAY", dateFailure.ErrorCode);

        var codeOnlyDateValidator = new InlineValidator<EdgeDateBox>();
        codeOnlyDateValidator.RuleFor(x => x.Offset).Date(d => d.Today(clock)).WithErrorCode("DATE_CODE");
        var codeOnlyDateFail = await codeOnlyDateValidator.ValidateAsync(
            okDate with { Offset = new DateTimeOffset(2026, 6, 16, 0, 0, 0, TimeSpan.Zero) }, ct);
        Assert.Equal("DATE_CODE", Assert.Single(codeOnlyDateFail.Errors).ErrorCode);

        var badDate = new EdgeDateBox(
            "2026-06-15",
            new DateOnly(2026, 6, 10),
            null,
            new DateOnly(2026, 6, 15),
            new DateOnly(2026, 6, 5),
            new DateTimeOffset(2026, 6, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTime(2026, 6, 20, 0, 0, 0, DateTimeKind.Utc));
        Assert.False((await dates.ValidateAsync(badDate, ct)).IsValid);

        var unsupportedDate = new InlineValidator<TimeOnlyBox>();
        unsupportedDate.RuleFor(x => x.Time).Date(d => d.Today(clock));
        await Assert.ThrowsAsync<InvalidOperationException>(() => unsupportedDate.ValidateAsync(new TimeOnlyBox(new TimeOnly(10, 0)), ct));
        Assert.Throws<ArgumentException>(() => dates.RuleFor(x => x.Raw).DateFormat(" "));

        var formats = new InlineValidator<EdgeFormatBox>();
        formats.RuleFor(x => x.Uuid).Uuid(4);
        formats.RuleFor(x => x.Color).HexColor();
        formats.RuleFor(x => x.Mac).MacAddress();
        formats.RuleFor(x => x.Json).Json();
        formats.RuleFor(x => x.Zone).Timezone();
        formats.RuleFor(x => x.Affix).StartsWith("a").EndsWith("z").NotMatches(@"\d");
        formats.RuleFor(x => x.Live).ActiveUrlAsync((_, _) => Task.FromResult(true));

        Assert.True((await formats.ValidateAsync(new EdgeFormatBox(null, "#abc", "AA-BB-CC-DD-EE-FF", "{}", "UTC", null, null), ct)).IsValid);
        var badFmt = await formats.ValidateAsync(new EdgeFormatBox(
            "550e8400-e29b-41d4-0716-446655440000", "#zzzzzz", "AA:BB:CC:DD:EE:GG", "   ", "", "b", "http://bad host"), ct);
        Assert.False(badFmt.IsValid);
        Assert.False((await formats.ValidateAsync(new EdgeFormatBox("not-guid", "123456", "short", "{}", "UTC", "az", null), ct)).IsValid);

        var dicts = new InlineValidator<DictBox>();
        dicts.RuleFor(x => x.Map).HasAnyKey("a").HasAllKeys("a", "b");
        dicts.RuleFor(x => x.ReadOnly).HasAnyKey("x");
        dicts.RuleFor(x => x.Items).Contains("a").DoesntContain("z");
        dicts.RuleFor(x => x.Member).InCollection(x => x.Source);
        Assert.True((await dicts.ValidateAsync(new DictBox(null, null, null, null, null), ct)).IsValid);
        Assert.True((await dicts.ValidateAsync(new DictBox(
            new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 },
            new NonGenericReadOnlyMap(new Dictionary<string, int> { ["x"] = 1 }),
            ["a", "b"], "a", ["a"]), ct)).IsValid);
        Assert.False((await dicts.ValidateAsync(new DictBox(
            new Dictionary<string, int> { ["c"] = 3 },
            new NonGenericReadOnlyMap(new Dictionary<string, int>()),
            ["b", "z"], "missing", null), ct)).IsValid);

        PasswordRule.SetDefaults(p => p.Min(10));
        try
        {
            Assert.Equal(10, PasswordRule.CreateDefault().MinLength);
        }
        finally
        {
            PasswordRule.SetDefaults(null);
        }

        AssertArgumentGuards();
    }

    private static void AssertArgumentGuards()
    {
        IRuleBuilder<FileBox, IFormFile?> nullFileRule = null!;
        IRuleBuilder<EdgeFormatBox, string?> nullStrRule = null!;
        IRuleBuilderInitial<ObjectBox, object?> nullInitRule = null!;
        IRuleBuilder<ObjectBox, object?> nullObjRule = null!;
        Assert.Throws<ArgumentNullException>(() => nullFileRule.UploadedFile());
        Assert.Throws<ArgumentNullException>(() => nullStrRule.ActiveUrlAsync());
        Assert.Throws<ArgumentNullException>(() => nullStrRule.HexColor());
        Assert.Throws<ArgumentNullException>(() => nullInitRule.Bail());
        Assert.Throws<ArgumentNullException>(() => nullObjRule.Filled());
        Assert.Throws<ArgumentNullException>(() => nullObjRule.Accepted());

        var v = new InlineValidator<DictBox>();
        Assert.Throws<ArgumentException>(() => v.RuleFor(x => x.Map).HasAnyKey(Array.Empty<string>()));
        Assert.Throws<ArgumentException>(() => v.RuleFor(x => x.Items).Contains(Array.Empty<string>()));
        Assert.Throws<ArgumentException>(() => v.RuleFor(x => x.Member).Prohibits());
        Assert.Throws<ArgumentException>(() => v.RuleFor(x => x.Member).Prohibits((Func<DictBox, object?>)null!));
        Assert.Throws<ArgumentException>(() => v.RuleFor(x => x.Member).RequiredWith());
        Assert.Throws<ArgumentException>(() => v.RuleFor(x => x.Member).RequiredWith((Func<DictBox, object?>)null!));
        Assert.Throws<ArgumentNullException>(() => v.RuleFor(x => x.Member).InCollection(null!));
    }

    private static void AssertObjectRule(Action<IRuleBuilderInitial<ObjectBox, object?>> configure, object?[] ok, object?[] bad)
    {
        var validator = new InlineValidator<ObjectBox>();
        configure(validator.RuleFor(x => x.Value));
        Assert.All(ok, value => Assert.True(validator.Validate(new ObjectBox(value)).IsValid));
        Assert.All(bad, value => Assert.False(validator.Validate(new ObjectBox(value)).IsValid));
    }

    private static bool ValidateDimensions(IFormFile file, Action<ImageDimensionsRule> configure)
    {
        var validator = new InlineValidator<FileBox>();
        validator.RuleFor(x => x.File).ImageDimensions(configure);
        return validator.Validate(new FileBox(file)).IsValid;
    }

    private static FormFile MakeFile(string name, string contentType, byte[] bytes) =>
        new(new MemoryStream(bytes), 0, bytes.Length, "file", name)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType,
        };

    private static byte[] MakeZeroPng()
    {
        var data = new byte[24];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(data, 0);
        return data;
    }

    private static FormFile MakePng(int width, int height)
    {
        var data = MakeZeroPng();
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20, 4), height);
        return MakeFile("pic.png", "image/png", data);
    }

    private static byte[] MakeBmpWithRawHeight(int width, int rawHeight)
    {
        var data = new byte[26];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22, 4), rawHeight);
        return data;
    }

    private static byte[] MakeJpegWithRst(int width, int height)
    {
        var data = new byte[22];
        data[0] = 0xFF;
        data[1] = 0xD8;
        data[2] = 0xFF;
        data[3] = 0xD0; // standalone RST0 marker
        data[4] = 0xFF;
        data[5] = 0xE0;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6, 2), 4);
        data[10] = 0xFF;
        data[11] = 0xC0;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12, 2), 9);
        data[14] = 8;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(15, 2), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(17, 2), (ushort)width);
        return data;
    }

    private static byte[] MakeWebp(string chunk, int byteIndex, byte value)
    {
        var data = new byte[30];
        "RIFF"u8.CopyTo(data);
        "WEBP"u8.CopyTo(data.AsSpan(8));
        Encoding.ASCII.GetBytes(chunk).CopyTo(data, 12);
        data[byteIndex] = value;
        return data;
    }

    private sealed record ObjectBox(object? Value);

    private sealed record PatchProhibitBox(bool Block, PatchField<string?> Patch, string? Text, string? Primary, string? Secondary);

    private sealed record PresenceToggleBox(bool Active, string? Value);

    private sealed record FileBox(IFormFile? File);

    private sealed record EdgeDateBox(
        string? Raw,
        DateOnly? Day,
        DateOnly? NullDay,
        DateOnly? RefDay,
        DateOnly? RefEnd,
        DateTimeOffset? Offset,
        DateTime? Utc);

    private sealed record TimeOnlyBox(TimeOnly Time);

    private sealed record EdgeFormatBox(string? Uuid, string? Color, string? Mac, string? Json, string? Zone, string? Affix, string? Live);

    private sealed record DictBox(
        Dictionary<string, int>? Map,
        IReadOnlyDictionary<string, int>? ReadOnly,
        string[]? Items,
        string? Member,
        string[]? Source);

    private sealed class NonGenericReadOnlyMap(Dictionary<string, int> inner) : IReadOnlyDictionary<string, int>
    {
        public int this[string key] => inner[key];

        public IEnumerable<string> Keys => inner.Keys;

        public IEnumerable<int> Values => inner.Values;

        public int Count => inner.Count;

        public bool ContainsKey(string key) => inner.ContainsKey(key);

        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => inner.GetEnumerator();

        public bool TryGetValue(string key, out int value) => inner.TryGetValue(key, out value);

        IEnumerator IEnumerable.GetEnumerator() => inner.GetEnumerator();
    }
}
