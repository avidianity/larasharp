namespace Larasharp.Tests.McpHost;

internal sealed record CallerOutput(string? RequestUser, string? CurrentUser, Guid Before, Guid After);
