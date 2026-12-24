using Larasharp.Framework.OAuth.Clients;
using Larasharp.Framework.OAuth.Consent;
using Larasharp.Framework.OAuth.Exceptions;
using System.Text.Json;

namespace Larasharp.Framework.OAuth.Endpoints;

/// <summary>Serves the consent page: it reads a pending request and sends back the decision of the user.</summary>
internal static class ConsentEndpoints
{
    internal static async Task ShowAsync(HttpContext context)
    {
        var (id, browser, userId) = await IdentifyAsync(context).ConfigureAwait(false);
        var services = context.RequestServices;
        var opened = await services.GetRequiredService<Approvals>()
            .OpenAsync(id, browser, userId, context.RequestAborted).ConfigureAwait(false);
        var options = services.GetRequiredService<OAuthOptions>();
        await OAuthResponse.WriteAsync(context, StatusCodes.Status200OK, json => Write(json, opened, options)).ConfigureAwait(false);
    }

    internal static Task ApproveAsync(HttpContext context) =>
        DecideAsync(context, (approvals, id, browser, userId) => approvals.ApproveAsync(id, browser, userId, context.RequestAborted));

    internal static Task DenyAsync(HttpContext context) =>
        DecideAsync(context, (approvals, id, browser, userId) => approvals.DenyAsync(id, browser, userId, context.RequestAborted));

    private static async Task DecideAsync(HttpContext context, Func<Approvals, string, string, string, Task<string>> decide)
    {
        RequireTrustedOrigin(context);
        var (id, browser, userId) = await IdentifyAsync(context).ConfigureAwait(false);
        using var body = await OAuthRequestBody.ReadJsonAsync(context).ConfigureAwait(false);
        var token = body.RootElement.ValueKind == JsonValueKind.Object ? ClientMetadata.Text(body.RootElement, "approval_token") : null;
        if (!BrowserBinding.IsApprovalToken(token, browser, id, userId))
        {
            throw new OAuthException(
                "invalid_approval_token", "Read the request again and send its approval_token.", StatusCodes.Status403Forbidden);
        }

        var target = await decide(context.RequestServices.GetRequiredService<Approvals>(), id, browser, userId).ConfigureAwait(false);
        await OAuthResponse.WriteAsync(context, StatusCodes.Status200OK, json => json.WriteString("redirect_to", target)).ConfigureAwait(false);
    }

    private static async Task<(string Id, string Browser, string UserId)> IdentifyAsync(HttpContext context)
    {
        var userId = await context.RequestServices.GetRequiredService<ApprovingUser>().RequireIdAsync(context).ConfigureAwait(false);
        var browser = context.RequestServices.GetRequiredService<BrowserBinding>().Read(context) ?? throw OAuthException.RequestNotFound();
        return ((string)context.Request.RouteValues["id"]!, browser, userId);
    }

    private static void RequireTrustedOrigin(HttpContext context)
    {
        var origin = context.Request.Headers.Origin.ToString();
        var options = context.RequestServices.GetRequiredService<OAuthOptions>();
        if (origin.Length > 0 && origin != OriginOf(options.ConsentUrl!) && origin != OriginOf(new Uri(options.Issuer)))
        {
            throw new OAuthException(
                "invalid_origin", "Only the consent page can decide on a request.", StatusCodes.Status403Forbidden);
        }
    }

    private static string OriginOf(Uri url) => url.GetLeftPart(UriPartial.Authority);

    private static void Write(Utf8JsonWriter json, OpenedRequest opened, OAuthOptions options)
    {
        var request = opened.Request;
        json.WriteStartObject("client");
        json.WriteString("id", request.ClientId);
        json.WriteString("name", request.ClientName);
        json.WriteString("host", ClientMetadataUrl.IsValid(request.ClientId) ? new Uri(request.ClientId).Host : null);
        json.WriteString("redirect_host", new Uri(request.RedirectUri).Host);
        json.WriteBoolean("is_loopback", RedirectUri.IsLoopback(request.RedirectUri));
        json.WriteBoolean("is_self_registered", opened.IsSelfRegistered);
        json.WriteEndObject();
        json.WriteStartArray("scopes");
        foreach (var name in request.Scopes)
        {
            json.WriteStartObject();
            json.WriteString("name", name);
            json.WriteString("description", options.FindScope(name)?.Description ?? name);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteString("resource", request.Resource);
        json.WriteString("expires_at", request.ExpiresAt);
        json.WriteBoolean("consent_required", opened.RequiresConsent);
        json.WriteString("approval_token", opened.ApprovalToken);
    }
}
