using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Validation;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

[Collection(PasswordRuleDefaultsGroup.Name)]
public sealed class FileMimeDetectionTests
{
    private const string DocxMime = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string XlsxMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string PptxMime = "application/vnd.openxmlformats-officedocument.presentationml.presentation";
    private static readonly byte[] OleHeader = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0];

    public FileMimeDetectionTests()
    {
        ValidationSetup.Apply(MessageCatalog.Load(AppContext.BaseDirectory));
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html><body>pwned</body></html>")]
    [InlineData("<script>alert(document.cookie)</script>")]
    [InlineData("%PD<html><head></head></html>")]
    [InlineData("  \n<HTML><SCRIPT src=x></SCRIPT></HTML>")]
    public void HtmlBytesDeclaredAsPdfFailPdfRules(string markup)
    {
        var file = MakeFile("invoice.pdf", "application/pdf", Encoding.UTF8.GetBytes(markup));

        Assert.False(Passes(file, r => r.Mimes("pdf")));
        Assert.False(Passes(file, r => r.MimeTypes("application/pdf")));
        Assert.False(Passes(file, r => r.Mimes("txt", "csv", "json", "xml")));
        Assert.True(Passes(file, r => r.Mimes("html")));
        Assert.True(Passes(file, r => r.MimeTypes("text/html")));
        Assert.True(Passes(file, r => r.MimeTypes("text/*")));
    }

    [Fact]
    public void ValidJsonContainingHtmlMarkupClassifiesAsJsonWhileRawHtmlStaysHtml()
    {
        var jsonWithHtml = MakeFile(
            "template.json",
            "application/json",
            """{"template":"<html><body><script>alert(1)</script></body></html>"}"""u8.ToArray());

        Assert.True(Passes(jsonWithHtml, r => r.Mimes("json")));
        Assert.True(Passes(jsonWithHtml, r => r.MimeTypes("application/json")));
        Assert.False(Passes(jsonWithHtml, r => r.Mimes("html")));

        var rawHtml = MakeFile(
            "payload.json",
            "application/json",
            "<html><body><script>alert(1)</script></body></html>"u8.ToArray());

        Assert.True(Passes(rawHtml, r => r.MimeTypes("text/html")));
        Assert.False(Passes(rawHtml, r => r.Mimes("json")));
        Assert.False(Passes(rawHtml, r => r.Mimes("pdf")));
    }

    [Theory]
    [InlineData("application/pdf", "pdf")]
    [InlineData("application/zip", "zip")]
    [InlineData("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "docx")]
    [InlineData("application/msword", "doc")]
    [InlineData("image/png", "png")]
    [InlineData("text/plain", "txt")]
    public void UnrecognizedBinaryBytesFailWhateverTheDeclaredType(string declared, string extension)
    {
        byte[][] payloads =
        [
            [],
            [0x00],
            [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00], // PE executable header
            [0x7F, 0x45, 0x4C, 0x46, 0x02, 0x01, 0x01, 0x00], // ELF executable header
            [0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x01, 0x02, 0x03],
            "hello\0world"u8.ToArray(),
            [0x68, 0x69, 0xC3, 0x28], // invalid UTF-8 sequence
            [0x68, 0x69, 0x7F], // DEL control byte
            [0x68, 0x69, 0xE2, 0x82], // truncated multi-byte sequence at end of file
            "PK\x03\x04 not really a zip archive"u8.ToArray(),
            [0xFF, 0xFB, 0xF0, 0x00], // MPEG frame sync with invalid bitrate index
            [0xFF, 0xEB, 0x90, 0x00], // MPEG frame sync with reserved version
            [0xFF, 0xF9, 0x90, 0x00], // MPEG frame sync with reserved layer
            [0xFF, 0xFB, 0x9C, 0x00], // MPEG frame sync with reserved sample rate
            [0xFF, 0x1B, 0x90, 0x00], // broken frame sync
        ];

        foreach (var payload in payloads)
        {
            var file = MakeFile($"upload.{extension}", declared, payload);
            Assert.False(Passes(file, r => r.Mimes(extension)), $"Mimes({extension}) accepted {Convert.ToHexString(payload)}");
            Assert.False(Passes(file, r => r.MimeTypes(declared)), $"MimeTypes({declared}) accepted {Convert.ToHexString(payload)}");
        }
    }

    public static TheoryData<string, string, string, byte[]> RealFormats() => new()
    {
        { "pdf", "application/pdf", "application/octet-stream", "%PDF-1.7\n1 0 obj\n<<>>\nendobj\n%%EOF"u8.ToArray() },
        { "zip", "application/zip", "application/octet-stream", MakeZip(("readme.txt", "hi")) },
        { "zip", "application/x-zip-compressed", "application/zip", MakeZip(("word/document.xml", "<w/>")) },
        { "zip", "application/zip", "application/zip", MakeEmptyZip() },
        { "docx", DocxMime, "application/octet-stream", MakeZip(("[Content_Types].xml", "<Types/>"), ("word/document.xml", "<w/>")) },
        { "xlsx", XlsxMime, "application/octet-stream", MakeZip(("[Content_Types].xml", "<Types/>"), ("xl/workbook.xml", "<x/>")) },
        { "pptx", PptxMime, "application/octet-stream", MakeZip(("_rels/.rels", "<r/>"), ("ppt/presentation.xml", "<p/>"), ("[Content_Types].xml", "<Types/>")) },
        { "gz", "application/gzip", "application/octet-stream", MakeGzip("compressed payload") },
        { "gz", "application/x-gzip", "application/x-gzip", MakeGzip("compressed payload") },
        { "doc", "application/msword", "application/msword", OleHeader },
        { "xls", "application/vnd.ms-excel", "application/vnd.ms-excel; charset=binary", OleHeader },
        { "ppt", "application/vnd.ms-powerpoint", "application/vnd.ms-powerpoint", OleHeader },
        { "mp3", "audio/mpeg", "application/octet-stream", "ID3\x04\x00\x00\x00\x00\x00\x00"u8.ToArray() },
        { "mp3", "audio/mp3", "audio/mpeg", [0xFF, 0xFB, 0x90, 0x64, 0x00, 0x00] },
        { "wav", "audio/wav", "application/octet-stream", "RIFF\x24\x00\x00\x00WAVEfmt "u8.ToArray() },
        { "wav", "audio/x-wav", "audio/x-wav", "RIFF\x24\x00\x00\x00WAVEfmt "u8.ToArray() },
        { "mp4", "video/mp4", "application/octet-stream", MakeFtyp("isom") },
        { "webm", "video/webm", "application/octet-stream", [0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81] },
        { "json", "application/json", "text/plain", "{\"name\":\"alice\",\"tags\":[1,2,3]}"u8.ToArray() },
        { "json", "text/json", "application/json", "\uFEFF  [ {\"a\": null}, true ]\n"u8.ToArray() },
        { "xml", "application/xml", "text/plain", "<?xml version=\"1.0\"?><root><item/></root>"u8.ToArray() },
        { "xml", "text/xml", "application/xml", "<?xml version=\"1.0\"?><root/>"u8.ToArray() },
        { "csv", "text/csv", "text/csv", "name,age\nalice,30\nbob,25\n"u8.ToArray() },
        { "csv", "text/plain", "application/vnd.ms-excel", "name,age\r\nalice,30\r\n"u8.ToArray() },
        { "txt", "text/plain", "application/pdf", "Plain notes with unicode: caf\u00E9 \u2713\tand a form feed\f."u8.ToArray() },
        { "txt", "text/plain", "text/plain", "{ this is not json"u8.ToArray() },
        { "png", "image/png", "application/octet-stream", MakePng() },
        { "jpg", "image/jpg", "application/octet-stream", MakeJpeg() },
        { "gif", "image/gif", "text/plain", "GIF89a\x10\x00\x10\x00\x00\x00\x00"u8.ToArray() },
        { "svg", "image/svg+xml", "text/plain", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray() },
    };

    [Theory]
    [MemberData(nameof(RealFormats))]
    public void RealFormatBytesPassTheirRules(string extension, string mimeType, string declared, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var file = MakeFile($"upload.{extension}", declared, bytes);

        Assert.True(Passes(file, r => r.Mimes(extension)), $"Mimes({extension}) rejected a real {extension} file");
        Assert.True(Passes(file, r => r.MimeTypes(mimeType)), $"MimeTypes({mimeType}) rejected a real {extension} file");
    }

    [Fact]
    public void BytesDecideBetweenLookalikeFormats()
    {
        var docx = MakeFile("report.docx", DocxMime, MakeZip(("[Content_Types].xml", "<Types/>"), ("word/document.xml", "<w/>")));
        Assert.False(Passes(docx, r => r.Mimes("zip", "xlsx", "pptx")));

        var plainCsv = MakeFile("data.csv", "text/plain", "a,b\n1,2\n"u8.ToArray());
        Assert.False(Passes(plainCsv, r => r.MimeTypes("text/csv")));

        var jsonAsCsv = MakeFile("data.csv", "text/csv", "[1,2,3]"u8.ToArray());
        Assert.False(Passes(jsonAsCsv, r => r.MimeTypes("text/csv")));
        Assert.True(Passes(jsonAsCsv, r => r.Mimes("json")));

        var oleUnknown = MakeFile("mystery.doc", "application/pdf", OleHeader);
        Assert.False(Passes(oleUnknown, r => r.Mimes("doc", "xls", "ppt", "pdf")));
        Assert.True(Passes(oleUnknown, r => r.MimeTypes("application/x-ole-storage")));

        var heic = MakeFile("photo.mp4", "video/mp4", MakeFtyp("heic"));
        Assert.False(Passes(heic, r => r.Mimes("mp4")));

        var deflateOnly = MakeFile("x.gz", "application/gzip", [0x1F, 0x8B, 0x00, 0x00]);
        Assert.False(Passes(deflateOnly, r => r.Mimes("gz")));

        var svgWithXmlProlog = MakeFile("x.xml", "application/xml", "<?xml version=\"1.0\"?><svg/>"u8.ToArray());
        Assert.False(Passes(svgWithXmlProlog, r => r.Mimes("xml")));
        Assert.True(Passes(svgWithXmlProlog, r => r.Mimes("svg")));

        var contentTypesOnly = MakeFile("x.zip", "application/zip", MakeZip(("[Content_Types].xml", "<Types/>"), ("docProps/app.xml", "<a/>")));
        Assert.True(Passes(contentTypesOnly, r => r.Mimes("zip")));
        Assert.False(Passes(contentTypesOnly, r => r.Mimes("docx", "xlsx", "pptx")));

        var spanned = MakeZip(("readme.txt", "hi"));
        "PK\x07\x08"u8.CopyTo(spanned);
        Assert.True(Passes(MakeFile("x.zip", "application/zip", spanned), r => r.Mimes("zip")));
        Assert.False(Passes(MakeFile("x.zip", "application/zip", "PK\x01\x02 central directory"u8.ToArray()), r => r.Mimes("zip")));

        var shortRead = new FormFile(new MemoryStream(), 0, 16, "file", "x.pdf") { Headers = new HeaderDictionary(), ContentType = "application/pdf" };
        Assert.False(Passes(shortRead, r => r.Mimes("pdf")));

        var xhtml = MakeFile("x.xml", "application/xml", "<?xml version=\"1.0\"?><html><body/></html>"u8.ToArray());
        Assert.False(Passes(xhtml, r => r.Mimes("xml")));
        Assert.True(Passes(xhtml, r => r.Mimes("html")));
    }

    [Fact]
    public void LargeTextIsScannedToTheEnd()
    {
        var boundary = new byte[65_535 + 2];
        boundary.AsSpan(0, 65_535).Fill((byte)'a');
        "\u00E9"u8.CopyTo(boundary.AsSpan(65_535));
        Assert.True(Passes(MakeFile("long.txt", "text/plain", boundary), r => r.Mimes("txt")));

        var trailingBinary = new byte[200_000];
        trailingBinary.AsSpan().Fill((byte)'a');
        trailingBinary[^1] = 0x00;
        Assert.False(Passes(MakeFile("long.txt", "text/plain", trailingBinary), r => r.Mimes("txt")));

        var longToken = Encoding.UTF8.GetBytes("{\"blob\":\"" + new string('x', 300_000) + "\"}");
        Assert.True(Passes(MakeFile("big.json", "application/json", longToken), r => r.Mimes("json")));

        var oversizedToken = Encoding.UTF8.GetBytes("[\"" + new string('x', 1_100_000) + "\"]");
        var oversized = MakeFile("huge.json", "application/json", oversizedToken);
        Assert.False(Passes(oversized, r => r.Mimes("json")));
        Assert.True(Passes(oversized, r => r.Mimes("txt")));

        var truncatedJson = MakeFile("cut.json", "application/json", Encoding.UTF8.GetBytes("[" + string.Join(',', Enumerable.Range(0, 30_000)) + ","));
        Assert.False(Passes(truncatedJson, r => r.Mimes("json")));
    }

    [Fact]
    public void DetectionDisposesEveryStreamAndHandlesNonSeekableZip()
    {
        var zip = MakeZip(("[Content_Types].xml", "<Types/>"), ("word/document.xml", "<w/>"));
        var seekable = new TrackingFormFile(zip, seekable: true, "application/zip");
        Assert.True(Passes(seekable, r => r.Mimes("docx")));
        Assert.NotEmpty(seekable.Opened);
        Assert.All(seekable.Opened, stream => Assert.True(stream.Disposed));

        var forwardOnly = new TrackingFormFile(zip, seekable: false, "application/zip");
        Assert.True(Passes(forwardOnly, r => r.Mimes("zip")));
        Assert.All(forwardOnly.Opened, stream => Assert.True(stream.Disposed));

        var json = new TrackingFormFile("{\"ok\":true}"u8.ToArray(), seekable: false, "application/json");
        Assert.True(Passes(json, r => r.Mimes("json")));
        Assert.All(json.Opened, stream => Assert.True(stream.Disposed));
    }

    [Fact]
    public void LeadingWhitespaceCommentsAndPolyglotsCannotBypassHtmlOrSvgDetection()
    {
        var paddedHtml = MakeFile(
            "notes.txt",
            "text/plain",
            Encoding.UTF8.GetBytes(new string(' ', 5_000) + "<!DOCTYPE html><html><body>xss</body></html>"));
        Assert.False(Passes(paddedHtml, r => r.Mimes("txt", "csv")));
        Assert.True(Passes(paddedHtml, r => r.Mimes("html")));

        var commentedHtml = MakeFile(
            "notes.txt",
            "text/plain",
            Encoding.UTF8.GetBytes("<!-- " + new string('x', 5_000) + " ---><script>alert(1)</script>"));
        Assert.False(Passes(commentedHtml, r => r.Mimes("txt")));
        Assert.True(Passes(commentedHtml, r => r.Mimes("html")));

        var paddedSvg = MakeFile(
            "icon.svg",
            "text/plain",
            Encoding.UTF8.GetBytes("   <!-- " + new string('y', 5_000) + " --><svg xmlns=\"http://www.w3.org/2000/svg\"/>"));
        Assert.True(Passes(paddedSvg, r => r.Mimes("svg")));
        Assert.False(Passes(paddedSvg, r => r.Mimes("txt")));

        var xmlPrologSvg = MakeFile(
            "icon.svg",
            "application/xml",
            Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><!-- " + new string('z', 5_000) + " --><!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\"><svg/>"));
        Assert.True(Passes(xmlPrologSvg, r => r.Mimes("svg")));
        Assert.False(Passes(xmlPrologSvg, r => r.Mimes("xml")));

        var svgPolyglotBytes = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>" + new string(' ', 600))
            .Concat(new byte[] { 0x00, 0xFF, 0xFE })
            .ToArray();
        var svgPolyglot = MakeFile("polyglot.svg", "image/svg+xml", svgPolyglotBytes);
        Assert.False(Passes(svgPolyglot, r => r.Mimes("svg")));
        Assert.False(Passes(svgPolyglot, r => r.MimeTypes("image/svg+xml")));
    }

    [Theory]
    [InlineData("<!DOCTYPE svg><svg xmlns=\"http://www.w3.org/2000/svg\"/>", "svg", true)]
    [InlineData("<!DOCTYPE svg [ {PAD} ]><svg xmlns=\"http://www.w3.org/2000/svg\"/>", "svg", true)]
    [InlineData("<!DOCTYPE svg [ <!ENTITY x \">\"> <!ENTITY y \"<\"> {PAD} ]><svg/>", "svg", true)]
    [InlineData("<!DOCTYPE svg [ <!ENTITY x '>'> <!ENTITY y '<'> {PAD} ]><svg/>", "svg", true)]
    [InlineData("<!DOCTYPE svg [ <!-- don't --> ]><svg xmlns=\"http://www.w3.org/2000/svg\"/>", "svg", true)]
    [InlineData("<!DOCTYPE svg [ <!-- > --> ]><svg xmlns=\"http://www.w3.org/2000/svg\"/>", "svg", true)]
    [InlineData("<!DOCTYPE svg [ <?pi > ?> ]><svg xmlns=\"http://www.w3.org/2000/svg\"/>", "svg", true)]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE svg [ <?pi > ?> ]><svg xmlns=\"http://www.w3.org/2000/svg\"/>", "svg", true)]
    [InlineData("<!DOCTYPE svg [ <?pi \"?> {PAD} ]><svg xmlns=\"http://www.w3.org/2000/svg\"/>", "svg", true)]
    [InlineData("<!DOCTYPE svg [ <?pi \"?> ]>{PAD}<svg xmlns=\"http://www.w3.org/2000/svg\"/>", "svg", true)]
    [InlineData("<!DOCTYPE svg [ <!-- don't --> {PAD} ]><script>alert(1)</script>", "html", false)]
    [InlineData("<!DOCTYPE svg [ <!-- don't --> ]>{PAD}<script>alert(1)</script>", "html", false)]
    [InlineData("<!DOCTYPE xhtml [ {PAD} ]><html><body>xss</body></html>", "html", false)]
    [InlineData("<!DOCTYPE custom [ <!-- unterminated", "txt", false)]
    [InlineData("<!DOCTYPE custom [ <?pi unterminated", "txt", false)]
    [InlineData("<!DOCTYPE custom [ <!ENTITY x \"unterminated", "txt", false)]
    [InlineData("<!DOCTYPE custom><custom/>", "txt", false)]
    [InlineData("<?pi ?><svg xmlns=\"http://www.w3.org/2000/svg\"/>", "svg", true)]
    [InlineData("<?pi {PAD} ?><script>alert(1)</script>", "html", false)]
    [InlineData("<?php echo 'hello'; ?>", "txt", false)]
    public void DoctypeWithoutXmlDeclarationCannotBypassSvgOrHtmlDetection(string template, string expectedExt, bool isSvgImage)
    {
        ArgumentNullException.ThrowIfNull(template);
        var content = template.Replace("{PAD}", new string(' ', 5_000), StringComparison.Ordinal);
        var file = MakeFile("upload.txt", "text/plain", Encoding.UTF8.GetBytes(content));

        Assert.True(Passes(file, r => r.Mimes(expectedExt)));
        Assert.Equal(isSvgImage, Passes(file, r => r.ImageFile(allowSvg: true)));
        if (expectedExt != "txt")
            Assert.False(Passes(file, r => r.Mimes("txt", "xml")));
        else
            Assert.False(Passes(file, r => r.Mimes("svg", "html")));
    }

    [Fact]
    public void MimesRejectsExtensionsWithoutContentDetection()
    {
        var error = Assert.Throws<ArgumentException>(() => new InlineValidator<FileBox>().RuleFor(x => x.File).Mimes("exe", "pdf", "custom"));
        Assert.Contains("exe, custom", error.Message, StringComparison.Ordinal);
    }

    private static bool Passes(IFormFile file, Action<IRuleBuilder<FileBox, IFormFile?>> configure)
    {
        var validator = new InlineValidator<FileBox>();
        configure(validator.RuleFor(x => x.File));
        return validator.Validate(new FileBox(file)).IsValid;
    }

    private static FormFile MakeFile(string name, string contentType, byte[] bytes) =>
        new(new MemoryStream(bytes), 0, bytes.Length, "file", name)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType,
        };

    private static byte[] MakeZip(params (string Name, string Content)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        return buffer.ToArray();
    }

    private static byte[] MakeFtyp(string brand) =>
        [0x00, 0x00, 0x00, 0x18, .. "ftyp"u8, .. Encoding.ASCII.GetBytes(brand), 0x00, 0x00, 0x02, 0x00];

    private static byte[] MakeEmptyZip()
    {
        var bytes = new byte[22];
        "PK\x05\x06"u8.CopyTo(bytes);
        return bytes;
    }

    private static byte[] MakeGzip(string content)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes(content));
        return buffer.ToArray();
    }

    private static byte[] MakePng()
    {
        var data = new byte[24];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(data, 0);
        data[19] = 4;
        data[23] = 4;
        return data;
    }

    private static byte[] MakeJpeg() =>
        [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x04, 0x00, 0x04, 0x01, 0x01, 0x11, 0x00, 0xFF, 0xD9];

    private sealed record FileBox(IFormFile? File);

    private sealed class TrackingFormFile(byte[] bytes, bool seekable, string contentType) : IFormFile
    {
        public List<TrackedStream> Opened { get; } = [];
        public string ContentType => contentType;
        public string ContentDisposition => string.Empty;
        public IHeaderDictionary Headers { get; } = new HeaderDictionary();
        public long Length => bytes.Length;
        public string Name => "file";
        public string FileName => "upload.bin";

        public Stream OpenReadStream()
        {
            var stream = new TrackedStream(bytes, seekable);
            Opened.Add(stream);
            return stream;
        }

        public void CopyTo(Stream target) => target.Write(bytes);

        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) =>
            target.WriteAsync(bytes, cancellationToken).AsTask();
    }

    private sealed class TrackedStream(byte[] bytes, bool seekable) : MemoryStream(bytes, writable: false)
    {
        public bool Disposed { get; private set; }

        public override bool CanSeek => seekable && base.CanSeek;

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
