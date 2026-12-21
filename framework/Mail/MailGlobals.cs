namespace Larasharp.Framework.Mail;

/// <summary>Global outgoing mail defaults and safety redirection (<c>alwaysTo</c>, <c>alwaysFrom</c>, <c>alwaysReplyTo</c>).</summary>
public sealed class MailGlobals
{
    private readonly Lock gate = new();
    private string? alwaysFrom;
    private string? alwaysFromName;
    private string? alwaysReplyTo;
    private string? alwaysTo;

    /// <summary>Gets the global fallback From address, if configured.</summary>
    public string? DefaultFrom
    {
        get { lock (gate) return alwaysFrom; }
    }

    /// <summary>Gets the global fallback From display name, if configured.</summary>
    public string? DefaultFromName
    {
        get { lock (gate) return alwaysFromName; }
    }

    /// <summary>Gets the global fallback Reply-To address, if configured.</summary>
    public string? DefaultReplyTo
    {
        get { lock (gate) return alwaysReplyTo; }
    }

    /// <summary>Gets the global recipient override address, if configured.</summary>
    public string? GlobalTo
    {
        get { lock (gate) return alwaysTo; }
    }

    /// <summary>Sets a global fallback From address and optional display name for outgoing mail.</summary>
    public MailGlobals AlwaysFrom(string address, string? name = null)
    {
        _ = MailValidator.ValidateAddress(address, nameof(address));
        if (name is not null)
            MailValidator.ValidateSingleLine(name, nameof(name));
        lock (gate)
        {
            alwaysFrom = address;
            alwaysFromName = name;
        }
        return this;
    }

    /// <summary>Sets a global fallback Reply-To address for outgoing mail.</summary>
    public MailGlobals AlwaysReplyTo(string address)
    {
        _ = MailValidator.ValidateAddress(address, nameof(address));
        lock (gate)
            alwaysReplyTo = address;
        return this;
    }

    /// <summary>Redirects every outgoing email to <paramref name="address"/> and clears CC, BCC, and additional To recipients.</summary>
    public MailGlobals AlwaysTo(string address)
    {
        _ = MailValidator.ValidateAddress(address, nameof(address));
        lock (gate)
            alwaysTo = address;
        return this;
    }

    /// <summary>Clears the global <see cref="GlobalTo"/> recipient redirect.</summary>
    public MailGlobals ClearAlwaysTo()
    {
        lock (gate)
            alwaysTo = null;
        return this;
    }

    /// <summary>Clears all global mail defaults and overrides.</summary>
    public MailGlobals Clear()
    {
        lock (gate)
        {
            alwaysFrom = null;
            alwaysFromName = null;
            alwaysReplyTo = null;
            alwaysTo = null;
        }
        return this;
    }

    /// <summary>Applies active global defaults and <c>alwaysTo</c> redirection to <paramref name="email"/>.</summary>
    public Email Apply(Email email)
    {
        ArgumentNullException.ThrowIfNull(email);
        string? from, fromName, replyTo, to;
        lock (gate)
        {
            from = alwaysFrom;
            fromName = alwaysFromName;
            replyTo = alwaysReplyTo;
            to = alwaysTo;
        }
        if (from is null && fromName is null && replyTo is null && to is null)
            return email;

        var updated = email with
        {
            From = email.From ?? from,
            FromName = email.FromName ?? fromName,
            ReplyTo = email.ReplyTo ?? replyTo,
        };
        if (to is not null)
            updated = updated with { To = to, AdditionalTo = [], Cc = [], Bcc = [] };
        return updated;
    }
}
