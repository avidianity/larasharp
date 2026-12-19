using Larasharp.Framework.Support;

namespace Larasharp.Framework.Config;

public sealed record DatabaseOptions(string Host, int Port, string Database, string Username, Secret Password);
