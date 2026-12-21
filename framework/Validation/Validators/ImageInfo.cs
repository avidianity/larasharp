namespace Larasharp.Framework.Validation.Validators;

/// <summary>Detected image MIME type and pixel dimensions from binary header bytes.</summary>
internal readonly record struct ImageInfo(string MimeType, int Width, int Height);
