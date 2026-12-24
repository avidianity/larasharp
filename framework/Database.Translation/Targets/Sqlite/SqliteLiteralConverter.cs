using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Converts PostgreSQL string literals into canonical SQLite literals matching <c>Larasharp.Database.Sqlite</c>.</summary>
internal static class SqliteLiteralConverter
{
    private const string UtcTimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffffffZ";
    private const string UnspecifiedTimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffffff";
    private const string TimeFormat = "HH:mm:ss.fffffff";

    private static readonly FrozenSet<string> TrueLiterals = new[] { "TRUE", "T", "1", "YES", "Y", "ON" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> FalseLiterals = new[] { "FALSE", "F", "0", "NO", "N", "OFF" }.ToFrozenSet(StringComparer.Ordinal);

    private delegate TranslatedExpr LiteralConverter(string literal, SqlValueType targetType, SqliteTranslationContext context);

    private static readonly FrozenDictionary<SqlValueType, LiteralConverter> Converters =
        new Dictionary<SqlValueType, LiteralConverter>
        {
            [SqlValueType.Uuid] = static (lit, _, ctx) => ConvertUuid(lit, ctx),
            [SqlValueType.Boolean] = static (lit, _, ctx) => ConvertBoolean(lit, ctx),
            [SqlValueType.Date] = static (lit, _, ctx) => ConvertDate(lit, ctx),
            [SqlValueType.Time] = static (lit, _, ctx) => ConvertTime(lit, ctx),
            [SqlValueType.Timestamp] = static (lit, _, ctx) => ConvertTimestamp(lit, ctx),
            [SqlValueType.Timestamptz] = static (lit, _, ctx) => ConvertTimestamptz(lit, ctx),
            [SqlValueType.SmallInt] = ConvertInteger,
            [SqlValueType.Integer] = ConvertInteger,
            [SqlValueType.BigInt] = ConvertInteger,
            [SqlValueType.Json] = ConvertJson,
            [SqlValueType.Jsonb] = ConvertJson,
            [SqlValueType.Bytea] = static (lit, _, ctx) => ConvertBytea(lit, ctx),
            [SqlValueType.Text] = static (lit, t, _) => new(SqliteIdentifierHelper.QuoteStringLiteral(lit), t),
            [SqlValueType.BinaryText] = static (lit, t, _) => new(SqliteIdentifierHelper.QuoteStringLiteral(lit), t),
        }.ToFrozenDictionary();

    internal static bool TryConvertStringLiteral(
        string literal,
        SqlValueType targetType,
        SqliteTranslationContext context,
        out TranslatedExpr converted)
    {
        if (Converters.TryGetValue(targetType, out var converter))
        {
            converted = converter(literal, targetType, context);
            return true;
        }
        converted = default;
        return false;
    }

    private static TranslatedExpr ConvertUuid(string literal, SqliteTranslationContext context)
    {
        if (!literal.All(static c => char.IsAsciiHexDigit(c) || c is '-' or '{' or '}') || !Guid.TryParse(literal, out var guid))
            return InvalidLiteral("uuid", literal, "Provide a valid UUID literal.", SqlValueType.Uuid, context);
        var lower = guid.ToString("D");
        return new TranslatedExpr(SqliteIdentifierHelper.QuoteStringLiteral(lower), SqlValueType.Uuid);
    }

    private static TranslatedExpr ConvertBoolean(string literal, SqliteTranslationContext context)
    {
        var trimmed = literal.Trim().ToUpperInvariant();
        if (TrueLiterals.Contains(trimmed))
            return new TranslatedExpr("1", SqlValueType.Boolean, IntLiteral: 1);
        if (FalseLiterals.Contains(trimmed))
            return new TranslatedExpr("0", SqlValueType.Boolean, IntLiteral: 0);
        return InvalidLiteral("boolean", literal, "Use true or false.", SqlValueType.Boolean, context);
    }

    private static TranslatedExpr ConvertDate(string literal, SqliteTranslationContext context)
    {
        if (!DateOnly.TryParseExact(literal.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return InvalidLiteral("date", literal, "Use yyyy-MM-dd format.", SqlValueType.Date, context);
        return FormatQuoted(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), SqlValueType.Date);
    }

    private static TranslatedExpr ConvertTime(string literal, SqliteTranslationContext context)
    {
        var trimmed = literal.Trim();
        if (trimmed.StartsWith("24:", StringComparison.Ordinal)
            || HasMoreThanSixFractionDigits(trimmed)
            || !TimeOnly.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            return InvalidLiteral("time", literal, "Use HH:mm:ss[.ffffff] format (00:00:00 through 23:59:59.999999).", SqlValueType.Time, context);
        }
        var truncated = new TimeOnly(time.Ticks - (time.Ticks % 10));
        return FormatQuoted(truncated.ToString(TimeFormat, CultureInfo.InvariantCulture), SqlValueType.Time);
    }

    private static TranslatedExpr ConvertTimestamp(string literal, SqliteTranslationContext context)
    {
        var trimmed = literal.Trim();
        if (!HasDatePrefix(trimmed)
            || HasMoreThanSixFractionDigits(trimmed)
            || HasExplicitOffset(trimmed)
            || !DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            return InvalidLiteral("timestamp", literal, "Use yyyy-MM-ddTHH:mm:ss[.ffffff] format without a timezone suffix.", SqlValueType.Timestamp, context);
        }
        var truncated = new DateTime(dt.Ticks - (dt.Ticks % 10), DateTimeKind.Unspecified);
        return FormatQuoted(truncated.ToString(UnspecifiedTimestampFormat, CultureInfo.InvariantCulture), SqlValueType.Timestamp);
    }

    private static TranslatedExpr ConvertTimestamptz(string literal, SqliteTranslationContext context)
    {
        var trimmed = literal.Trim();
        if (!HasDatePrefix(trimmed)
            || HasMoreThanSixFractionDigits(trimmed)
            || !DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
        {
            return InvalidLiteral("timestamptz", literal, "Use ISO-8601 format such as yyyy-MM-ddTHH:mm:ss[.ffffff]Z.", SqlValueType.Timestamptz, context);
        }
        var utc = dto.ToUniversalTime();
        var truncated = new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);
        return FormatQuoted(truncated.ToString(UtcTimestampFormat, CultureInfo.InvariantCulture), SqlValueType.Timestamptz);
    }

    private static TranslatedExpr ConvertInteger(string literal, SqlValueType targetType, SqliteTranslationContext context)
    {
        if (!long.TryParse(literal.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            || (targetType == SqlValueType.SmallInt && value is < short.MinValue or > short.MaxValue)
            || (targetType == SqlValueType.Integer && value is < int.MinValue or > int.MaxValue))
        {
            return InvalidLiteral(targetType.ToString(), literal, "Use a valid integer literal within range.", targetType, context);
        }
        return new TranslatedExpr(value.ToString(CultureInfo.InvariantCulture), targetType, IntLiteral: value, IsNegativeLiteral: value < 0);
    }

    private static TranslatedExpr ConvertJson(string literal, SqlValueType targetType, SqliteTranslationContext context)
    {
        try
        {
            using var doc = JsonDocument.Parse(literal);
            if (!ValidateJsonElement(doc.RootElement, context))
                return new TranslatedExpr("NULL", targetType);
        }
        catch (JsonException)
        {
            return InvalidLiteral("json", literal, "Provide valid JSON text.", targetType, context);
        }
        return FormatQuoted(literal, targetType);
    }

    private static bool ValidateJsonElement(JsonElement element, SqliteTranslationContext context)
    {
        if (element.ValueKind == JsonValueKind.Object)
            return ValidateJsonObject(element, context);
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().All(item => ValidateJsonElement(item, context));
        if (element.ValueKind == JsonValueKind.Number)
        {
            var raw = element.GetRawText();
            if (raw.Contains('e', StringComparison.OrdinalIgnoreCase))
            {
                context.Fail("json/jsonb literal with exponent",
                    "PostgreSQL jsonb normalizes scientific-notation numbers (for example 1e2 to 100), whereas SQLite keeps the original text.",
                    "Write JSON numbers in plain decimal form without scientific notation.");
                return false;
            }
        }
        return true;
    }

    private static bool ValidateJsonObject(JsonElement element, SqliteTranslationContext context)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in element.EnumerateObject())
        {
            if (!keys.Add(prop.Name))
            {
                context.Fail("json/jsonb literal with duplicate key",
                    $"Duplicate JSON key '{prop.Name}' is resolved differently in PostgreSQL (last wins) and SQLite (first wins).",
                    "Remove duplicate keys from JSON literals.");
                return false;
            }
            if (!ValidateJsonElement(prop.Value, context))
                return false;
        }
        return true;
    }

    private static TranslatedExpr ConvertBytea(string literal, SqliteTranslationContext context)
    {
        if (!literal.StartsWith("\\x", StringComparison.OrdinalIgnoreCase))
        {
            return InvalidLiteral("bytea", literal,
                "Use PostgreSQL hex bytea format '\\x...' (escape format is not supported).",
                SqlValueType.Bytea, context);
        }
        var hex = literal[2..];
        if ((hex.Length & 1) != 0 || !hex.All(char.IsAsciiHexDigit))
        {
            return InvalidLiteral("bytea", literal,
                "Provide an even number of hexadecimal digits after '\\x'.",
                SqlValueType.Bytea, context);
        }
        return new TranslatedExpr($"X'{hex.ToUpperInvariant()}'", SqlValueType.Bytea);
    }

    private static TranslatedExpr FormatQuoted(string formatted, SqlValueType type) =>
        new(SqliteIdentifierHelper.QuoteStringLiteral(formatted), type);

    private static TranslatedExpr InvalidLiteral(
        string kind,
        string literal,
        string suggestion,
        SqlValueType type,
        SqliteTranslationContext context)
    {
        context.Fail($"{kind} literal", $"Literal '{literal}' is not a valid {kind}.", suggestion);
        return new TranslatedExpr("NULL", type);
    }

    private static bool HasDatePrefix(string trimmed) =>
        trimmed.Length >= 10
        && char.IsAsciiDigit(trimmed[0])
        && char.IsAsciiDigit(trimmed[1])
        && char.IsAsciiDigit(trimmed[2])
        && char.IsAsciiDigit(trimmed[3])
        && trimmed[4] == '-'
        && trimmed[7] == '-';

    private static bool HasMoreThanSixFractionDigits(string trimmed)
    {
        var dot = trimmed.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
            return false;
        var count = 0;
        for (var i = dot + 1; i < trimmed.Length && char.IsAsciiDigit(trimmed[i]); i++)
            count++;
        return count > 6;
    }

    private static bool HasExplicitOffset(string trimmed)
    {
        if (trimmed.Length > 0 && trimmed[^1] is 'Z' or 'z')
            return true;
        var tIndex = trimmed.IndexOfAny(['T', 't', ' ']);
        if (tIndex < 0)
            return false;
        var timePart = trimmed[(tIndex + 1)..];
        return timePart.Contains('+', StringComparison.Ordinal) || timePart.Contains('-', StringComparison.Ordinal);
    }
}
