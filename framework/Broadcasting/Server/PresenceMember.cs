using System.Text.Json;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed record PresenceMember(string UserId, JsonElement UserInfo);
