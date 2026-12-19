using Larasharp.Platform.Support;

namespace Larasharp.Platform.Config;

public sealed record DatabaseOptions(string Host, int Port, string Database, string Username, Secret Password);
