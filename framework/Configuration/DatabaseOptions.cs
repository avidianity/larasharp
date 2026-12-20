using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

public sealed record DatabaseOptions(string Host, int Port, string Database, string Username, Secret Password);
