using System.Buffers.Binary;
using System.Text;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Inspects uploaded file header bytes to detect real image formats and pixel dimensions.</summary>
internal static class ImageHeader
{
    private const int MaxHeaderBytes = 65_536;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Vp8Sync = [0x9D, 0x01, 0x2A];
    private static readonly byte[] StartOfFrameMarkers = [0xC0, 0xC1, 0xC2, 0xC3, 0xC5, 0xC6, 0xC7, 0xC9, 0xCA, 0xCB, 0xCD, 0xCE, 0xCF];

    public static ImageInfo? Inspect(IFormFile file, bool allowSvg = false)
    {
        if (file.Length <= 0)
        {
            return null;
        }

        var buffer = ReadHeader(file);
        return buffer.Length == 0 ? null : DetectFormat(buffer, allowSvg);
    }

    private static ImageInfo? DetectFormat(ReadOnlySpan<byte> data, bool allowSvg) =>
        TryPng(data)
        ?? TryGif(data)
        ?? TryBmp(data)
        ?? TryWebp(data)
        ?? TryJpeg(data)
        ?? TryAvif(data)
        ?? (allowSvg ? TrySvg(data) : null);

    private static byte[] ReadHeader(IFormFile file)
    {
        var count = (int)Math.Min(file.Length, MaxHeaderBytes);
        var buffer = new byte[count];
        using var stream = file.OpenReadStream();
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, total, count - total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total == count ? buffer : buffer[..total];
    }

    private static ImageInfo? TryPng(ReadOnlySpan<byte> data)
    {
        if (data.Length < 24 || !data[..8].SequenceEqual(PngSignature))
        {
            return null;
        }

        return CreateIfPositive("image/png",
            BinaryPrimitives.ReadInt32BigEndian(data.Slice(16, 4)),
            BinaryPrimitives.ReadInt32BigEndian(data.Slice(20, 4)));
    }

    private static ImageInfo? TryGif(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10 || (!data[..6].SequenceEqual("GIF87a"u8) && !data[..6].SequenceEqual("GIF89a"u8)))
        {
            return null;
        }

        return CreateIfPositive("image/gif",
            BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(6, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(8, 2)));
    }

    private static ImageInfo? TryBmp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 26 || !data[..2].SequenceEqual("BM"u8))
        {
            return null;
        }

        return CreateIfPositive("image/bmp",
            BinaryPrimitives.ReadInt32LittleEndian(data.Slice(18, 4)),
            Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(22, 4))));
    }

    private static ImageInfo? TryWebp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 30 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return null;
        }

        var chunk = data.Slice(12, 4);
        if (chunk.SequenceEqual("VP8X"u8))
            return ParseWebpVp8X(data);
        if (chunk.SequenceEqual("VP8 "u8))
            return ParseWebpVp8(data);
        return chunk.SequenceEqual("VP8L"u8) ? ParseWebpVp8L(data) : null;
    }

    private static ImageInfo ParseWebpVp8X(ReadOnlySpan<byte> data) =>
        new("image/webp", 1 + (data[24] | (data[25] << 8) | (data[26] << 16)), 1 + (data[27] | (data[28] << 8) | (data[29] << 16)));

    private static ImageInfo? ParseWebpVp8(ReadOnlySpan<byte> data) =>
        data.Slice(23, 3).SequenceEqual(Vp8Sync)
            ? CreateIfPositive("image/webp",
                BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(26, 2)) & 0x3FFF,
                BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(28, 2)) & 0x3FFF)
            : null;

    private static ImageInfo? ParseWebpVp8L(ReadOnlySpan<byte> data)
    {
        if (data[20] != 0x2F)
            return null;
        var bits = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(21, 4));
        return new ImageInfo("image/webp", (int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
    }

    private static ImageInfo? TryJpeg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            return null;
        }

        var offset = 2;
        while (TryAdvanceJpegSegment(data, ref offset, out var marker, out var length))
        {
            if (StartOfFrameMarkers.AsSpan().Contains(marker) && length >= 7)
            {
                return CreateIfPositive("image/jpeg",
                    BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 5, 2)),
                    BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 3, 2)));
            }

            offset += length;
        }

        return new ImageInfo("image/jpeg", 0, 0);
    }

    private static bool TryAdvanceJpegSegment(ReadOnlySpan<byte> data, ref int offset, out byte marker, out int length)
    {
        marker = 0;
        length = 0;
        while (offset + 2 <= data.Length && data[offset] == 0xFF)
        {
            while (offset < data.Length && data[offset] == 0xFF)
                offset++;
            if (offset >= data.Length)
                return false;
            marker = data[offset++];
            if (IsStandaloneJpegMarker(marker))
                continue;
            if (offset + 2 > data.Length)
                return false;
            length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
            return length >= 2 && offset + length <= data.Length;
        }

        return false;
    }

    private static bool IsStandaloneJpegMarker(byte marker) =>
        marker is 0xD8 or 0xD9 or 0x01 || (marker >= 0xD0 && marker <= 0xD7);

    private static ImageInfo? TryAvif(ReadOnlySpan<byte> data) =>
        data.Length >= 12
        && data.Slice(4, 4).SequenceEqual("ftyp"u8)
        && (data.Slice(8, 4).SequenceEqual("avif"u8) || data.Slice(8, 4).SequenceEqual("avis"u8))
            ? new ImageInfo("image/avif", 0, 0)
            : null;

    private static ImageInfo? TrySvg(ReadOnlySpan<byte> data)
    {
        var head = Encoding.UTF8.GetString(data[..Math.Min(data.Length, 512)]).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
            || (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
                && head.Contains("<svg", StringComparison.OrdinalIgnoreCase))
            ? new ImageInfo("image/svg+xml", 0, 0)
            : null;
    }

    private static ImageInfo? CreateIfPositive(string mime, int width, int height) =>
        width > 0 && height > 0 ? new ImageInfo(mime, width, height) : null;
}
