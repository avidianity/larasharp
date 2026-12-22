using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Validation;
using System.Buffers.Binary;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

[Collection(PasswordRuleDefaultsGroup.Name)]
public sealed class FileAndPasswordRulesTests
{
    public FileAndPasswordRulesTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Fact]
    public void FileSizeExtensionAndMimeRulesValidateUploads()
    {
        var validator = new InlineValidator<FilePayload>();
        validator.RuleFor(x => x.Upload).UploadedFile();
        validator.RuleFor(x => x.Sized).MinFileSize(4).MaxFileSize(16);
        validator.RuleFor(x => x.Exact).ExactFileSize(6);
        validator.RuleFor(x => x.Ranged).FileSizeBetween(2, 8);
        validator.RuleFor(x => x.Typed).Extensions("pdf", ".txt").Mimes("pdf", "txt").MimeTypes("application/pdf", "text/*");

        Assert.True(validator.Validate(new FilePayload(null, null, null, null, null)).IsValid);

        var ok = new FilePayload(
            MakeFile("doc.txt", "text/plain", "hello"u8.ToArray()),
            MakeFile("mid.bin", "application/octet-stream", new byte[8]),
            MakeFile("six.bin", "application/octet-stream", new byte[6]),
            MakeFile("rng.bin", "application/octet-stream", new byte[4]),
            MakeFile("report.PDF", "application/pdf; charset=utf-8", "%PDF-1.7"u8.ToArray()));
        Assert.True(validator.Validate(ok).IsValid);

        var bad = new FilePayload(
            MakeFile("", "text/plain", []),
            MakeFile("tiny.bin", "application/octet-stream", new byte[2]),
            MakeFile("wrong.bin", "application/octet-stream", new byte[3]),
            MakeFile("huge.bin", "application/octet-stream", new byte[20]),
            MakeFile("bad.exe", "application/octet-stream", [1, 2, 3]));
        var failed = validator.Validate(bad);
        Assert.False(failed.IsValid);
        var fileMessages = failed.Errors.Select(e => e.ErrorMessage).ToHashSet(StringComparer.Ordinal);
        string[] expectedFileMessages =
        [
            "The upload field must be a file.",
            "The sized field must be at least 4 bytes.",
            "The exact field must be 6 bytes.",
            "The ranged field must be between 2 and 8 bytes.",
            "The typed field must have one of the following extensions: pdf, txt.",
            "The typed field must be a file of type: pdf, txt.",
            "The typed field must be a file of type: application/pdf, text/*.",
        ];
        Assert.All(expectedFileMessages, expected => Assert.Contains(expected, fileMessages));

        Assert.Throws<ArgumentOutOfRangeException>(() => validator.RuleFor(x => x.Sized).MinFileSize(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => validator.RuleFor(x => x.Sized).FileSizeBetween(10, 5));
        Assert.Throws<ArgumentException>(() => validator.RuleFor(x => x.Typed).Extensions(" "));
        Assert.Throws<ArgumentException>(() => validator.RuleFor(x => x.Typed).Mimes());
        Assert.Throws<ArgumentException>(() => validator.RuleFor(x => x.Typed).MimeTypes(" "));
    }

    [Fact]
    public void ImageHeaderAndDimensionsRulesDetectRealFormatsAndRejectSpoofs()
    {
        var imageValidator = new InlineValidator<ImagePayload>();
        imageValidator.RuleFor(x => x.Photo).ImageFile();
        imageValidator.RuleFor(x => x.Vector).ImageFile(allowSvg: true);
        imageValidator.RuleFor(x => x.Avatar).ImageDimensions(d => d.Width(200).Height(100).MinWidth(100).MaxWidth(400).MinHeight(50).MaxHeight(200).Ratio(2.0));

        var png = MakePng(200, 100);
        var gif = MakeGif(120, 60, "GIF89a");
        var bmp = MakeBmp(80, 40);
        var webpVp8X = MakeWebpVp8X(160, 80);
        var webpVp8 = MakeWebpVp8(160, 80);
        var webpVp8L = MakeWebpVp8L(160, 80);
        var jpeg = MakeJpeg(200, 100);
        var avif = MakeAvif();
        var svg = MakeFile("icon.svg", "image/svg+xml", Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'></svg>"));
        var xmlSvg = MakeFile("icon2.svg", "image/svg+xml", Encoding.UTF8.GetBytes("<?xml version='1.0'?><svg></svg>"));
        var spoofed = MakeFile("fake.png", "image/png", Encoding.UTF8.GetBytes("not actually a png"));

        foreach (var validImage in new[] { png, gif, bmp, webpVp8X, webpVp8, webpVp8L, jpeg, avif })
        {
            Assert.True(imageValidator.Validate(new ImagePayload(validImage, svg, png)).IsValid);
        }

        Assert.True(imageValidator.Validate(new ImagePayload(png, xmlSvg, jpeg)).IsValid);
        Assert.False(imageValidator.Validate(new ImagePayload(svg, svg, png)).IsValid);
        Assert.False(imageValidator.Validate(new ImagePayload(spoofed, spoofed, spoofed)).IsValid);
        Assert.False(imageValidator.Validate(new ImagePayload(png, svg, MakePng(100, 100))).IsValid);

        var dimsBad = imageValidator.Validate(new ImagePayload(png, svg, MakeGif(50, 50, "GIF87a")));
        Assert.Contains(dimsBad.Errors, e => e.ErrorMessage == "The avatar field has invalid image dimensions.");

        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageDimensionsRule().Width(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageDimensionsRule().Ratio(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageDimensionsRule().Ratio(double.NaN));
    }

    [Fact]
    public async Task PasswordRulesAndConfirmedDoNotLeakSecrets()
    {
        var validator = new InlineValidator<PasswordPayload>();
        validator.RuleFor(x => x.Secret)
            .Password(p => p.Min(10).Letters().MixedCase().Numbers().Symbols())
            .Confirmed(x => x.SecretConfirmation);
        validator.RuleFor(x => x.Current).CurrentPasswordAsync((pwd, _) => Task.FromResult(pwd == "old-secret"));

        var ct = TestContext.Current.CancellationToken;
        Assert.True((await validator.ValidateAsync(new PasswordPayload(null, null, null), ct)).IsValid);
        Assert.True((await validator.ValidateAsync(new PasswordPayload("StrongPass1!", "StrongPass1!", "old-secret"), ct)).IsValid);

        var weak = await validator.ValidateAsync(new PasswordPayload("weak", "mismatch", "wrong"), ct);
        Assert.False(weak.IsValid);
        var weakMessages = weak.Errors.Select(e => e.ErrorMessage).ToArray();
        string[] expectedWeakMessages =
        [
            "The secret field must be at least 10 characters.",
            "The secret field must contain at least one uppercase and one lowercase letter.",
            "The secret field must contain at least one number.",
            "The secret field must contain at least one symbol.",
            "The secret field confirmation does not match.",
            "The password is incorrect.",
        ];
        Assert.All(expectedWeakMessages, expected => Assert.Contains(expected, weakMessages));
        Assert.DoesNotContain(weakMessages, message => message.Contains("weak", StringComparison.Ordinal));

        var digitsOnly = await validator.ValidateAsync(new PasswordPayload("1234567890!", "1234567890!", "old-secret"), ct);
        Assert.Contains(digitsOnly.Errors, e => e.ErrorMessage == "The secret field must contain at least one letter.");

        using (PasswordRule.UseDefaults(p => p.Min(12).Numbers()))
        {
            var defaultValidator = new InlineValidator<DefaultPasswordPayload>();
            defaultValidator.RuleFor(x => x.Password).Password();
            Assert.False((await defaultValidator.ValidateAsync(new DefaultPasswordPayload("short"), ct)).IsValid);
            Assert.True((await defaultValidator.ValidateAsync(new DefaultPasswordPayload("longenough12"), ct)).IsValid);
        }

        // Custom .WithMessage(...) and .WithErrorCode(...) are honored on PasswordValidator.
        var customMessageValidator = new InlineValidator<DefaultPasswordPayload>();
        customMessageValidator.RuleFor(x => x.Password)
            .Password(p => p.Min(10).Numbers())
            .WithMessage("Custom password policy requires at least {MinLength} chars.")
            .WithErrorCode("WEAK_PWD");
        var customResult = await customMessageValidator.ValidateAsync(new DefaultPasswordPayload("short"), ct);
        var singleError = Assert.Single(customResult.Errors);
        Assert.Equal("Custom password policy requires at least 10 chars.", singleError.ErrorMessage);
        Assert.Equal("WEAK_PWD", singleError.ErrorCode);

        var customCodeOnlyValidator = new InlineValidator<DefaultPasswordPayload>();
        customCodeOnlyValidator.RuleFor(x => x.Password)
            .Password(p => p.Min(10).Numbers())
            .WithErrorCode("PWD_CODE");
        var codeOnlyResult = await customCodeOnlyValidator.ValidateAsync(new DefaultPasswordPayload("short"), ct);
        Assert.Equal(2, codeOnlyResult.Errors.Count);
        Assert.All(codeOnlyResult.Errors, failure => Assert.Equal("PWD_CODE", failure.ErrorCode));

        Assert.Throws<ArgumentOutOfRangeException>(() => new PasswordRule().Min(0));
    }

    private static FormFile MakeFile(string name, string contentType, byte[] bytes) =>
        new(new MemoryStream(bytes), 0, bytes.Length, "file", name)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType,
        };

    private static FormFile MakePng(int width, int height)
    {
        var data = new byte[24];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(data, 0);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20, 4), height);
        return MakeFile("pic.png", "image/png", data);
    }

    private static FormFile MakeGif(int width, int height, string header)
    {
        var data = new byte[10];
        Encoding.ASCII.GetBytes(header).CopyTo(data, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6, 2), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8, 2), (ushort)height);
        return MakeFile("pic.gif", "image/gif", data);
    }

    private static FormFile MakeBmp(int width, int height)
    {
        var data = new byte[26];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22, 4), -height);
        return MakeFile("pic.bmp", "image/bmp", data);
    }

    private static FormFile MakeWebpVp8X(int width, int height)
    {
        var data = new byte[30];
        "RIFF"u8.CopyTo(data);
        "WEBP"u8.CopyTo(data.AsSpan(8));
        "VP8X"u8.CopyTo(data.AsSpan(12));
        var w = width - 1;
        var h = height - 1;
        data[24] = (byte)(w & 0xFF);
        data[25] = (byte)((w >> 8) & 0xFF);
        data[26] = (byte)((w >> 16) & 0xFF);
        data[27] = (byte)(h & 0xFF);
        data[28] = (byte)((h >> 8) & 0xFF);
        data[29] = (byte)((h >> 16) & 0xFF);
        return MakeFile("pic.webp", "image/webp", data);
    }

    private static FormFile MakeWebpVp8(int width, int height)
    {
        var data = new byte[30];
        "RIFF"u8.CopyTo(data);
        "WEBP"u8.CopyTo(data.AsSpan(8));
        "VP8 "u8.CopyTo(data.AsSpan(12));
        data[23] = 0x9D;
        data[24] = 0x01;
        data[25] = 0x2A;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26, 2), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28, 2), (ushort)height);
        return MakeFile("lossy.webp", "image/webp", data);
    }

    private static FormFile MakeWebpVp8L(int width, int height)
    {
        var data = new byte[30];
        "RIFF"u8.CopyTo(data);
        "WEBP"u8.CopyTo(data.AsSpan(8));
        "VP8L"u8.CopyTo(data.AsSpan(12));
        data[20] = 0x2F;
        var packed = (uint)(width - 1) | ((uint)(height - 1) << 14);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(21, 4), packed);
        return MakeFile("lossless.webp", "image/webp", data);
    }

    private static FormFile MakeJpeg(int width, int height)
    {
        var data = new byte[20];
        data[0] = 0xFF;
        data[1] = 0xD8;
        data[2] = 0xFF;
        data[3] = 0xE0;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4, 2), 4);
        data[8] = 0xFF;
        data[9] = 0xC0;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(10, 2), 9);
        data[12] = 8;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(13, 2), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(15, 2), (ushort)width);
        return MakeFile("pic.jpg", "image/jpeg", data);
    }

    private static FormFile MakeAvif()
    {
        var data = new byte[16];
        "ftypavif"u8.CopyTo(data.AsSpan(4));
        return MakeFile("pic.avif", "image/avif", data);
    }

    private sealed record FilePayload(IFormFile? Upload, IFormFile? Sized, IFormFile? Exact, IFormFile? Ranged, IFormFile? Typed);

    private sealed record ImagePayload(IFormFile? Photo, IFormFile? Vector, IFormFile? Avatar);

    private sealed record PasswordPayload(string? Secret, string? SecretConfirmation, string? Current);

    private sealed record DefaultPasswordPayload(string? Password);
}
