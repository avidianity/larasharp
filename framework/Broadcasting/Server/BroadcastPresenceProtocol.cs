using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Broadcasting.Server;

internal static class BroadcastPresenceProtocol
{
    internal const string EventDelta = "larasharp:presence:delta";
    internal const string EventHeartbeat = "larasharp:presence:heartbeat";
    internal const string EventSyncRequest = "larasharp:presence:sync_request";
    internal const string EventSnapshot = "larasharp:presence:snapshot";
    internal const string EventGoodbye = "larasharp:presence:goodbye";

    internal const int MaxSnapshotPartBytes = 32 * 1024;
    internal const int MaxDeltaBatchEntries = 128;
    internal const int MaxDeltaBatchBytes = 32 * 1024;

    internal static bool IsPresenceEvent(string eventName) =>
        eventName.StartsWith("larasharp:presence:", StringComparison.Ordinal);

    internal static string EncodeDelta(long seq, IReadOnlyList<DeltaEntry> changes)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("seq", seq);
            writer.WriteStartArray("changes");
            foreach (var entry in changes)
            {
                writer.WriteStartObject();
                writer.WriteString("c", entry.Channel);
                writer.WriteString("u", entry.UserId);
                writer.WriteBoolean("p", entry.Member is not null);
                if (entry.Member is not null)
                {
                    writer.WritePropertyName("i");
                    entry.Member.UserInfo.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal static string EncodeHeartbeat(long seq) =>
        $"{{\"seq\":{seq}}}";

    internal static string EncodeSyncRequest(string? targetNodeId)
    {
        if (targetNodeId is null)
            return "{}";
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("target", targetNodeId);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal static string EncodeGoodbye() => "{}";

    internal static List<string> EncodeSnapshotParts(
        string snapshotId,
        long seq,
        IReadOnlyList<SnapshotEntry> members,
        int maxPartBytes = MaxSnapshotPartBytes)
    {
        var limit = Math.Max(256, maxPartBytes);
        var chunks = SplitSnapshotChunks(members, limit);
        var total = chunks.Count;
        var encoded = new List<string>(total);
        for (var part = 0; part < total; part++)
            encoded.Add(EncodeSnapshotPart(snapshotId, seq, part, total, chunks[part]));
        return encoded;
    }

    private static List<List<SnapshotEntry>> SplitSnapshotChunks(IReadOnlyList<SnapshotEntry> members, int maxPartBytes)
    {
        var chunks = new List<List<SnapshotEntry>>();
        var current = new List<SnapshotEntry>();
        var currentBytes = 96;
        foreach (var entry in members)
        {
            var entryBytes = EstimateEntryBytes(entry.Channel, entry.UserId, entry.Member);
            if (current.Count > 0 && currentBytes + entryBytes > maxPartBytes)
            {
                chunks.Add(current);
                current = [];
                currentBytes = 96;
            }
            current.Add(entry);
            currentBytes += entryBytes;
        }
        if (chunks.Count == 0 || current.Count > 0)
            chunks.Add(current);
        return chunks;
    }

    private static string EncodeSnapshotPart(string snapshotId, long seq, int part, int total, List<SnapshotEntry> members)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", snapshotId);
            writer.WriteNumber("seq", seq);
            writer.WriteNumber("part", part);
            writer.WriteNumber("total", total);
            writer.WriteStartArray("members");
            foreach (var entry in members)
            {
                writer.WriteStartObject();
                writer.WriteString("c", entry.Channel);
                writer.WriteString("u", entry.UserId);
                writer.WritePropertyName("i");
                entry.Member.UserInfo.WriteTo(writer);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal static int EstimateEntryBytes(string channel, string userId, PresenceMember? member) =>
        32
        + Encoding.UTF8.GetByteCount(channel)
        + Encoding.UTF8.GetByteCount(userId)
        + (member is null ? 0 : Encoding.UTF8.GetByteCount(member.UserInfo.GetRawText()));

    internal static bool TryParseDelta(string dataJson, out long seq, out List<DeltaEntry> changes)
    {
        seq = 0;
        changes = [];
        if (!TryParseObject(dataJson, out var doc))
            return false;
        using (doc)
        {
            var root = doc.RootElement;
            if (!TryGetNonNegativeInt64(root, "seq", out seq)
                || !root.TryGetProperty("changes", out var arr)
                || arr.ValueKind != JsonValueKind.Array)
            {
                return false;
            }
            foreach (var item in arr.EnumerateArray())
            {
                if (!TryParseDeltaEntry(item, out var entry))
                    return false;
                changes.Add(entry);
            }
            return true;
        }
    }

    internal static bool TryParseHeartbeat(string dataJson, out long seq)
    {
        seq = 0;
        if (!TryParseObject(dataJson, out var doc))
            return false;
        using (doc)
            return TryGetNonNegativeInt64(doc.RootElement, "seq", out seq);
    }

    internal static bool TryParseSyncRequest(string dataJson, out string? targetNodeId)
    {
        targetNodeId = null;
        if (!TryParseObject(dataJson, out var doc))
            return false;
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("target", out var prop) || prop.ValueKind == JsonValueKind.Null)
                return true;
            if (prop.ValueKind != JsonValueKind.String)
                return false;
            var target = prop.GetString();
            if (string.IsNullOrEmpty(target))
                return false;
            targetNodeId = target;
            return true;
        }
    }

    internal static bool TryParseSnapshotPart(string dataJson, out SnapshotPart part)
    {
        part = default;
        if (!TryParseObject(dataJson, out var doc))
            return false;
        using (doc)
        {
            if (!TryParseSnapshotHeader(doc.RootElement, out var id, out var seq, out var partIndex, out var total, out var arr))
                return false;
            var members = new List<SnapshotEntry>();
            foreach (var item in arr.EnumerateArray())
            {
                if (!TryParseSnapshotEntry(item, out var entry))
                    return false;
                members.Add(entry);
            }
            part = new SnapshotPart(id, seq, partIndex, total, members);
            return true;
        }
    }

    private static bool TryParseSnapshotHeader(
        JsonElement root, out string id, out long seq, out int partIndex, out int total, out JsonElement membersArray)
    {
        id = "";
        seq = 0;
        partIndex = 0;
        total = 0;
        membersArray = default;
        return TryGetString(root, "id", out id)
            && TryGetNonNegativeInt64(root, "seq", out seq)
            && TryGetInt32(root, "part", out partIndex)
            && TryGetInt32(root, "total", out total)
            && total > 0 && partIndex >= 0 && partIndex < total
            && root.TryGetProperty("members", out membersArray)
            && membersArray.ValueKind == JsonValueKind.Array;
    }

    private static bool TryParseDeltaEntry(JsonElement item, out DeltaEntry entry)
    {
        entry = default;
        if (item.ValueKind != JsonValueKind.Object
            || !TryGetString(item, "c", out var channel)
            || !TryGetString(item, "u", out var userId)
            || !item.TryGetProperty("p", out var presentProp)
            || presentProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return false;
        }
        PresenceMember? member = null;
        if (presentProp.GetBoolean())
        {
            var userInfo = item.TryGetProperty("i", out var infoProp) ? infoProp.Clone() : EmptyObject();
            member = new PresenceMember(userId, userInfo);
        }
        entry = new DeltaEntry(channel, userId, member);
        return true;
    }

    private static bool TryParseSnapshotEntry(JsonElement item, out SnapshotEntry entry)
    {
        entry = default;
        if (item.ValueKind != JsonValueKind.Object
            || !TryGetString(item, "c", out var channel)
            || !TryGetString(item, "u", out var userId))
        {
            return false;
        }
        var userInfo = item.TryGetProperty("i", out var infoProp) ? infoProp.Clone() : EmptyObject();
        entry = new SnapshotEntry(channel, userId, new PresenceMember(userId, userInfo));
        return true;
    }

    private static bool TryParseObject(string json, out JsonDocument document)
    {
        document = null!;
        if (string.IsNullOrWhiteSpace(json))
            return false;
        try
        {
            var parsed = JsonDocument.Parse(json);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                parsed.Dispose();
                return false;
            }
            document = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetString(JsonElement obj, string name, out string value)
    {
        value = "";
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
            return false;
        var text = prop.GetString();
        if (string.IsNullOrEmpty(text))
            return false;
        value = text;
        return true;
    }

    private static bool TryGetNonNegativeInt64(JsonElement obj, string name, out long value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt64(out value)
            && value >= 0;
    }

    private static bool TryGetInt32(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out value);
    }

    private static JsonElement EmptyObject()
    {
        using var empty = JsonDocument.Parse("{}");
        return empty.RootElement.Clone();
    }

    internal readonly record struct DeltaEntry(string Channel, string UserId, PresenceMember? Member);
    internal readonly record struct SnapshotEntry(string Channel, string UserId, PresenceMember Member);
    internal readonly record struct SnapshotPart(string Id, long Seq, int Part, int Total, List<SnapshotEntry> Members);
}
