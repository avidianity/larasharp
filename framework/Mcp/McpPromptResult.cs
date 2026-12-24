using ModelContextProtocol.Protocol;

namespace Larasharp.Framework.Mcp;

/// <summary>The messages of a prompt, in order.</summary>
public sealed class McpPromptResult
{
    private readonly List<PromptMessage> messages;

    private McpPromptResult(List<PromptMessage> messages) => this.messages = messages;

    /// <summary>Gets the messages in order.</summary>
    public IReadOnlyList<PromptMessage> Messages => messages.AsReadOnly();

    /// <summary>Starts a prompt with a user message.</summary>
    public static McpPromptResult User(string text) => new([Message(Role.User, text)]);

    /// <summary>Adds a user message.</summary>
    public McpPromptResult ThenUser(string text) => new([.. messages, Message(Role.User, text)]);

    /// <summary>Adds an assistant message.</summary>
    public McpPromptResult ThenAssistant(string text) => new([.. messages, Message(Role.Assistant, text)]);

    private static PromptMessage Message(Role role, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new PromptMessage { Role = role, Content = new TextContentBlock { Text = text } };
    }
}
