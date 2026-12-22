using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Support;

[DebuggerDisplay("***")]
[JsonConverter(typeof(Converter))]
public sealed class Secret(string value) : IEquatable<Secret>
{
    private readonly string value = value ?? throw new ArgumentNullException(nameof(value));

    public bool IsEmpty => value.Length == 0;

    public string Reveal() => value;

    public bool Matches(string? candidate) =>
        candidate is not null && FixedTimeEquals(value, candidate);

    public bool Equals(Secret? other) =>
        other is not null && FixedTimeEquals(value, other.value);

    public override bool Equals(object? obj) => obj is Secret other && Equals(other);

    public override int GetHashCode() => string.GetHashCode(value, StringComparison.Ordinal);

    public static bool operator ==(Secret? left, Secret? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(Secret? left, Secret? right) => !(left == right);

    public override string ToString() => "***";

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftHash = SHA256.HashData(Encoding.UTF8.GetBytes(left));
        var rightHash = SHA256.HashData(Encoding.UTF8.GetBytes(right));
        return CryptographicOperations.FixedTimeEquals(leftHash, rightHash);
    }

    private sealed class Converter : JsonConverter<Secret>
    {
        public override Secret Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("Secret values cannot be deserialized directly from JSON.");

        public override void Write(Utf8JsonWriter writer, Secret value, JsonSerializerOptions options) =>
            throw new NotSupportedException("Secret values cannot be serialized to JSON.");
    }
}
