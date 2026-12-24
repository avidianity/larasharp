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
            [SqlValueType.Text] = static (lit, t, _) => new(SqliteIdentifierHelper.QuoteStringLiteral(lit), t, StringLiteral: lit),
            [SqlValueType.BinaryText] = static (lit, t, _) => new(SqliteIdentifierHelper.QuoteStringLiteral(lit), t, StringLiteral: lit),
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
        if (!Guid.TryParse(literal, out var guid))
            return InvalidLiteral("uuid", literal, "Provide a valid UUID literal.", SqlValueType.Uuid, context);
        var lower = guid.ToString("D");
        return new TranslatedExpr(SqliteIdentifierHelper.QuoteStringLiteral(lower), SqlValueType.Uuid, StringLiteral: lower);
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
        if (!TimeOnly.TryParse(literal.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return InvalidLiteral("time", literal, "Use HH:mm:ss format.", SqlValueType.Time, context);
        return FormatQuoted(time.ToString(TimeFormat, CultureInfo.InvariantCulture), SqlValueType.Time);
    }

    private static TranslatedExpr ConvertTimestamp(string literal, SqliteTranslationContext context)
    {
        var trimmed = literal.Trim();
        if (HasExplicitOffset(trimmed) || !DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return InvalidLiteral("timestamp", literal, "Use yyyy-MM-ddTHH:mm:ss format without a timezone suffix.", SqlValueType.Timestamp, context);
        return FormatQuoted(dt.ToString(UnspecifiedTimestampFormat, CultureInfo.InvariantCulture), SqlValueType.Timestamp);
    }

    private static TranslatedExpr ConvertTimestamptz(string literal, SqliteTranslationContext context)
    {
        if (!DateTimeOffset.TryParse(literal.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            return InvalidLiteral("timestamptz", literal, "Use ISO-8601 format such as yyyy-MM-ddTHH:mm:ssZ.", SqlValueType.Timestamptz, context);
        return FormatQuoted(dto.ToUniversalTime().ToString(UtcTimestampFormat, CultureInfo.InvariantCulture), SqlValueType.Timestamptz);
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
            using var _ = JsonDocument.Parse(literal);
        }
        catch (JsonException)
        {
            return InvalidLiteral("json", literal, "Provide valid JSON text.", targetType, context);
        }
        return FormatQuoted(literal, targetType);
    }

    private static TranslatedExpr FormatQuoted(string formatted, SqlValueType type) =>
        new(SqliteIdentifierHelper.QuoteStringLiteral(formatted), type, StringLiteral: formatted);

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
