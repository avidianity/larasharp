using Google.Protobuf;
using Google.Protobuf.Reflection;
using System.Collections;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Verifies that no unhandled protobuf AST field is set on a translated node (fail-closed).</summary>
internal static class SqliteFieldGuard
{
    internal static void EnsureOnlyHandledFields(
        IMessage message,
        ReadOnlySpan<int> handledFieldNumbers,
        SqliteTranslationContext context)
    {
        foreach (var field in message.Descriptor.Fields.InDeclarationOrder())
        {
            if (IsMetadataField(field.Name) || Contains(handledFieldNumbers, field.FieldNumber))
                continue;

            var value = field.Accessor.GetValue(message);
            if (!IsSet(field, value))
                continue;

            context.Fail(
                $"{message.Descriptor.Name}.{field.Name}",
                $"PostgreSQL syntax field '{field.Name}' on '{message.Descriptor.Name}' is not supported by the SQLite translator.",
                "Rewrite without this PostgreSQL-specific clause, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite file.");
        }
    }

    private static bool IsMetadataField(string name) =>
        name is "location" or "stmt_location" or "stmt_len" or "is_local";

    private static bool Contains(ReadOnlySpan<int> fieldNumbers, int target)
    {
        foreach (var number in fieldNumbers)
        {
            if (number == target)
                return true;
        }
        return false;
    }

    private static bool IsSet(FieldDescriptor field, object? value)
    {
        if (value is null)
            return false;
        if (field.IsRepeated)
            return value is ICollection collection && collection.Count > 0;
        if (value is string s)
            return s.Length > 0;
        if (value is ByteString bs)
            return bs.Length > 0;
        if (value is IConvertible convertible)
            return convertible.ToDouble(System.Globalization.CultureInfo.InvariantCulture) != 0;
        return true;
    }
}
