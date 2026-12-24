using System.Text.Json;

namespace Larasharp.Framework.Support.Contracts;

/// <summary>Writes a strongly-typed identifier directly to a <see cref="Utf8JsonWriter"/> without reflection.</summary>
public interface ITypedIdJsonValue
{
    void WriteJsonValue(Utf8JsonWriter writer);
}
