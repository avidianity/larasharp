using Larasharp.Framework.Support;
using Larasharp.Framework.Support.Contracts;
using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Database.Drivers;

/// <summary>Encodes arrays and lists of scalar values and typed IDs as JSON arrays for SQLite <c>json_each()</c> without reflection.</summary>
internal static class SqliteArrayParameterEncoder
{
    internal static bool TryEncode(object value, out string json)
    {
        if (value is string or byte[])
        {
            json = string.Empty;
            return false;
        }
        return TryEncodePrimitives(value, out json) || TryEncodeIdentifiers(value, out json);
    }

    private static bool TryEncodePrimitives(object value, out string json) =>
        value switch
        {
            IEnumerable<short> shorts => Write(shorts, static (w, v) => w.WriteNumberValue(v), out json),
            IEnumerable<short?> nullableShorts => WriteNullable(nullableShorts, static (w, v) => w.WriteNumberValue(v), out json),
            IEnumerable<int> ints => Write(ints, static (w, v) => w.WriteNumberValue(v), out json),
            IEnumerable<int?> nullableInts => WriteNullable(nullableInts, static (w, v) => w.WriteNumberValue(v), out json),
            IEnumerable<long> longs => Write(longs, static (w, v) => w.WriteNumberValue(v), out json),
            IEnumerable<long?> nullableLongs => WriteNullable(nullableLongs, static (w, v) => w.WriteNumberValue(v), out json),
            IEnumerable<string?> strings => WriteRef(strings, static (w, v) => w.WriteStringValue(v), out json),
            _ => Fail(out json),
        };

    private static bool TryEncodeIdentifiers(object value, out string json) =>
        value switch
        {
            IEnumerable<Guid> guids => Write(guids, static (w, v) => w.WriteStringValue(v.ToString("D")), out json),
            IEnumerable<Guid?> nullableGuids => WriteNullable(nullableGuids, static (w, v) => w.WriteStringValue(v.ToString("D")), out json),
            IEnumerable<Ulid> ulids => Write(ulids, static (w, v) => w.WriteStringValue(v.ToString()), out json),
            IEnumerable<Ulid?> nullableUlids => WriteNullable(nullableUlids, static (w, v) => w.WriteStringValue(v.ToString()), out json),
            IEnumerable<ITypedIdJsonValue?> typedIds => WriteRef(typedIds, static (w, v) => v.WriteJsonValue(w), out json),
            _ => Fail(out json),
        };

    private static bool Write<T>(IEnumerable<T> items, Action<Utf8JsonWriter, T> writeElement, out string json)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var item in items)
                writeElement(writer, item);
            writer.WriteEndArray();
        }
        json = Encoding.UTF8.GetString(buffer.WrittenSpan);
        return true;
    }

    private static bool WriteNullable<T>(IEnumerable<T?> items, Action<Utf8JsonWriter, T> writeElement, out string json)
        where T : struct =>
        Write(items, (w, v) =>
        {
            if (v.HasValue)
                writeElement(w, v.Value);
            else
                w.WriteNullValue();
        }, out json);

    private static bool WriteRef<T>(IEnumerable<T?> items, Action<Utf8JsonWriter, T> writeElement, out string json)
        where T : class =>
        Write(items, (w, v) =>
        {
            if (v is not null)
                writeElement(w, v);
            else
                w.WriteNullValue();
        }, out json);

    private static bool Fail(out string json)
    {
        json = string.Empty;
        return false;
    }
}
