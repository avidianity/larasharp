using Larasharp.Framework.Support;

namespace Larasharp.Framework.Mail;

public sealed record SmtpOptions(string Host, int Port, bool StartTls = true, string? Username = null, Secret? Password = null);
