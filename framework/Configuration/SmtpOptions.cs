using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

public sealed record SmtpOptions(string Host, int Port, bool StartTls = true, string? Username = null, Secret? Password = null);
