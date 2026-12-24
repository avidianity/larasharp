using System.Text.Json;

namespace Larasharp.Framework.Support.Contracts;

internal interface ITypedIdJson<TSelf> where TSelf : class, ITypedIdJson<TSelf>
{
    static abstract TSelf ReadJson(ref Utf8JsonReader reader);
    static abstract TSelf ReadJsonPropertyName(ref Utf8JsonReader reader);
    void WriteJson(Utf8JsonWriter writer);
    void WriteJsonPropertyName(Utf8JsonWriter writer);
}
