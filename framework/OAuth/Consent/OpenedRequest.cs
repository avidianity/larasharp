namespace Larasharp.Framework.OAuth.Consent;

/// <summary>A pending request as the consent page shows it to its user.</summary>
internal sealed record OpenedRequest(PendingRequest Request, bool IsSelfRegistered, bool RequiresConsent, string ApprovalToken);
