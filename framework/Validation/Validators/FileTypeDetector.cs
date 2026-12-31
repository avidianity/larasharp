using System.Buffers;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>
/// Detects the MIME type of an uploaded file from its actual bytes.
/// The client-supplied Content-Type is consulted only to choose between formats the bytes cannot tell apart,
/// such as legacy Office documents that share the OLE2 container or plain text that is meant as CSV.
/// </summary>
internal static class FileTypeDetector
{
    internal const string Html = "text/html";
    internal const string Svg = "image/svg+xml";
    internal const string PlainText = "text/plain";
    internal const string Csv = "text/csv";
    internal const string Json = "application/json";
    internal const string Xml = "application/xml";
    internal const string Zip = "application/zip";
    internal const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    internal const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    internal const string Pptx = "application/vnd.openxmlformats-officedocument.presentationml.presentation";
    internal const string OleStorage = "application/x-ole-storage";

    private const int HeadBytes = 4_096;
    private const int TextChunkBytes = 65_536;
    private const int MaxJsonTokenBytes = 1_048_576;
    private const int MaxZipEntries = 4_096;

    private static readonly byte[] OleSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    private static readonly byte[] EbmlSignature = [0x1A, 0x45, 0xDF, 0xA3];
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly string[] OleDeclaredTypes = ["application/msword", "application/vnd.ms-excel", "application/vnd.ms-powerpoint"];
    private static readonly string[] HtmlMarkers = ["<!doctype html", "<html", "<script", "<body", "<head", "<iframe"];
    private static readonly string[] NonVideoFtypBrands = ["heic", "heix", "heim", "heis", "hevc", "hevx", "mif1", "msf1"];

    /// <summary>Returns the MIME type proven by the file bytes, or <see langword="null"/> when the bytes are not a supported format.</summary>
    public static string? Detect(IFormFile file, string declaredType)
    {
        if (file.Length <= 0)
        {
            return null;
        }

        if (ImageHeader.Inspect(file, allowSvg: false) is { } image)
        {
            return image.MimeType;
        }

        var head = ReadHead(file);
        if (head.Length == 0)
        {
            return null;
        }

        return DetectBinary(file, head, declaredType) ?? DetectText(file, declaredType);
    }

    private static byte[] ReadHead(IFormFile file)
    {
        var buffer = new byte[(int)Math.Min(file.Length, HeadBytes)];
        using var stream = file.OpenReadStream();
        var total = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return total == buffer.Length ? buffer : buffer[..total];
    }

    private static string? DetectBinary(IFormFile file, ReadOnlySpan<byte> head, string declaredType) =>
        DetectDocument(file, head, declaredType) ?? DetectMedia(head);

    private static string? DetectDocument(IFormFile file, ReadOnlySpan<byte> head, string declaredType)
    {
        if (head.StartsWith("%PDF-"u8))
            return "application/pdf";
        if (IsZipSignature(head))
            return InspectZip(file);
        if (head.Length >= 3 && head[0] == 0x1F && head[1] == 0x8B && head[2] == 0x08)
            return "application/gzip";
        if (!head.StartsWith(OleSignature))
            return null;
        return OleDeclaredTypes.FirstOrDefault(type => type.Equals(declaredType, StringComparison.OrdinalIgnoreCase)) ?? OleStorage;
    }

    private static string? DetectMedia(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith("ID3"u8) || IsMpegAudioFrame(head))
            return "audio/mpeg";
        if (head.Length >= 12 && head.StartsWith("RIFF"u8) && head.Slice(8, 4).SequenceEqual("WAVE"u8))
            return "audio/wav";
        if (IsVideoFtyp(head))
            return "video/mp4";
        return head.StartsWith(EbmlSignature) ? "video/webm" : null;
    }

    private static bool IsZipSignature(ReadOnlySpan<byte> head) =>
        head.Length >= 4
        && head[0] == (byte)'P'
        && head[1] == (byte)'K'
        && ((head[2] == 0x03 && head[3] == 0x04) || (head[2] == 0x05 && head[3] == 0x06) || (head[2] == 0x07 && head[3] == 0x08));

    private static string? InspectZip(IFormFile file)
    {
        using var stream = file.OpenReadStream();
        if (!stream.CanSeek)
        {
            return Zip;
        }

        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            return ClassifyZipEntries(archive.Entries);
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    private static string ClassifyZipEntries(IReadOnlyCollection<ZipArchiveEntry> entries)
    {
        var hasContentTypes = false;
        string? office = null;
        foreach (var entry in entries.Take(MaxZipEntries))
        {
            var name = entry.FullName;
            hasContentTypes |= name.Equals("[Content_Types].xml", StringComparison.Ordinal);
            office ??= OfficePart(name);
        }

        return hasContentTypes && office is not null ? office : Zip;
    }

    private static string? OfficePart(string name)
    {
        if (name.StartsWith("word/", StringComparison.Ordinal))
            return Docx;
        if (name.StartsWith("xl/", StringComparison.Ordinal))
            return Xlsx;
        return name.StartsWith("ppt/", StringComparison.Ordinal) ? Pptx : null;
    }

    private static bool IsMpegAudioFrame(ReadOnlySpan<byte> head)
    {
        if (head.Length < 4 || head[0] != 0xFF || (head[1] & 0xE0) != 0xE0)
        {
            return false;
        }

        var version = (head[1] >> 3) & 0x03;
        var layer = (head[1] >> 1) & 0x03;
        var bitrate = (head[2] >> 4) & 0x0F;
        var sampleRate = (head[2] >> 2) & 0x03;
        return version != 0x01 && layer != 0x00 && bitrate is not (0x00 or 0x0F) && sampleRate != 0x03;
    }

    private static bool IsVideoFtyp(ReadOnlySpan<byte> head)
    {
        if (head.Length < 12 || !head.Slice(4, 4).SequenceEqual("ftyp"u8))
        {
            return false;
        }

        var brand = Encoding.ASCII.GetString(head.Slice(8, 4));
        return !NonVideoFtypBrands.Contains(brand, StringComparer.Ordinal);
    }

    internal static bool IsSvgDocument(IFormFile file)
    {
        var text = MarkupHeadReader.ReadSignificantHead(file, HeadBytes);
        if (text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!text.StartsWith("<?", StringComparison.Ordinal) && !IsNonHtmlDoctype(text))
            return false;
        return MarkupHeadReader.ReadXmlRootHead(file, HeadBytes).StartsWith("<svg", StringComparison.OrdinalIgnoreCase);
    }

    private static string? DetectText(IFormFile file, string declaredType)
    {
        if (!IsCleanUtf8Text(file))
        {
            return null;
        }

        var text = MarkupHeadReader.ReadSignificantHead(file, HeadBytes);
        if ((text.StartsWith('{', StringComparison.Ordinal) || text.StartsWith('[', StringComparison.Ordinal)) && IsJsonDocument(file))
            return Json;
        if (ClassifyMarkup(file, text) is { } markupMime)
            return markupMime;
        return Csv.Equals(declaredType, StringComparison.OrdinalIgnoreCase) ? Csv : PlainText;
    }

    private static string? ClassifyMarkup(IFormFile file, string text)
    {
        if (text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
            return Svg;
        if (text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            return ClassifyXmlDocument(file, text);
        if ((text.StartsWith("<?", StringComparison.Ordinal) || IsNonHtmlDoctype(text))
            && ClassifyPrologDocument(file) is { } prologMime)
            return prologMime;
        return ContainsHtmlMarker(text) ? Html : null;
    }

    private static bool IsNonHtmlDoctype(string text) =>
        text.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)
        && !text.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase);

    private static string? ClassifyPrologDocument(IFormFile file)
    {
        var root = MarkupHeadReader.ReadXmlRootHead(file, HeadBytes);
        if (root.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
            return Svg;
        return ContainsHtmlMarker(root) ? Html : null;
    }

    private static string ClassifyXmlDocument(IFormFile file, string text)
    {
        var root = MarkupHeadReader.ReadXmlRootHead(file, HeadBytes);
        if (root.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
            return Svg;
        if (ContainsHtmlMarker(root) || ContainsHtmlMarker(text))
            return Html;
        return Xml;
    }

    private static bool ContainsHtmlMarker(string text) =>
        HtmlMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase));

    /// <summary>Streams the whole file and accepts it only when every byte is valid UTF-8 without NUL or binary control characters.</summary>
    internal static bool IsCleanUtf8Text(IFormFile file)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(TextChunkBytes + 4);
        try
        {
            using var stream = file.OpenReadStream();
            var carry = 0;
            while (true)
            {
                var read = stream.Read(buffer, carry, TextChunkBytes);
                var available = carry + read;
                var final = read == 0;
                if (!TryScanText(buffer.AsSpan(0, available), final, out var consumed))
                    return false;
                if (final)
                    return true;
                carry = available - consumed;
                buffer.AsSpan(consumed, carry).CopyTo(buffer);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool TryScanText(ReadOnlySpan<byte> data, bool final, out int consumed)
    {
        consumed = 0;
        while (consumed < data.Length)
        {
            var current = data[consumed];
            if (current < 0x80)
            {
                if (IsBinaryControl(current))
                    return false;
                consumed++;
                continue;
            }

            var status = Rune.DecodeFromUtf8(data[consumed..], out _, out var length);
            if (status == OperationStatus.NeedMoreData && !final)
                return true;
            if (status != OperationStatus.Done)
                return false;
            consumed += length;
        }

        return true;
    }

    private static bool IsBinaryControl(byte value) =>
        value is < 0x20 and not ((byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0C) || value == 0x7F;

    /// <summary>Streams the whole file through a forward-only JSON reader so large documents never load into memory at once.</summary>
    private static bool IsJsonDocument(IFormFile file)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(TextChunkBytes);
        try
        {
            using var stream = file.OpenReadStream();
            var state = new JsonReaderState(new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });
            var pending = stream.ReadAtLeast(buffer.AsSpan(0, Utf8Bom.Length), Utf8Bom.Length, throwOnEndOfStream: false);
            if (buffer.AsSpan(0, pending).SequenceEqual(Utf8Bom))
                pending = 0;
            while (true)
            {
                if (pending == buffer.Length && !TryGrow(ref buffer))
                    return false;

                var read = stream.Read(buffer, pending, buffer.Length - pending);
                var available = pending + read;
                var final = read == 0;
                var reader = new Utf8JsonReader(buffer.AsSpan(0, available), final, state);
                while (reader.Read())
                {
                }

                if (final)
                    return true;

                state = reader.CurrentState;
                pending = available - (int)reader.BytesConsumed;
                buffer.AsSpan((int)reader.BytesConsumed, pending).CopyTo(buffer);
            }
        }
        catch (JsonException)
        {
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool TryGrow(ref byte[] buffer)
    {
        if (buffer.Length >= MaxJsonTokenBytes)
        {
            return false;
        }

        var larger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
        buffer.CopyTo(larger, 0);
        ArrayPool<byte>.Shared.Return(buffer);
        buffer = larger;
        return true;
    }
}
