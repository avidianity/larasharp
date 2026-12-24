using System.Text;
using System.Text.Json.Nodes;

namespace Larasharp.Tests.Support.Http;

public static class CookiePayloadTamper
{
    public static string FlipBase64Field(string payload, string field)
    {
        ArgumentException.ThrowIfNullOrEmpty(payload);
        ArgumentException.ThrowIfNullOrEmpty(field);
        var node = JsonNode.Parse(Convert.FromBase64String(payload))!.AsObject();
        var bytes = Convert.FromBase64String(node[field]!.GetValue<string>());
        bytes[0] ^= 0xFF;
        node[field] = Convert.ToBase64String(bytes);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(node.ToJsonString()));
    }
}
