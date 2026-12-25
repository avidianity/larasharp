# MCP servers

`Larasharp.Mcp` lets AI clients use an application through the Model Context Protocol (MCP).
An application writes small tool, resource and prompt classes, registers a server, and maps it to a route.
The package builds on the official `ModelContextProtocol.AspNetCore` SDK, which implements the protocol itself.
It serves clients of protocol versions 2026-07-28, 2025-11-25, 2025-06-18, 2025-03-26 and 2024-11-05.

The package is optional, and the installer does not add it.
An application without it has no MCP code, commands or routes.

## Set up

Add the package and its provider:

```sh
dotnet add app package Larasharp.Mcp
```

```csharp
// bootstrap/Providers.cs
internal static IServiceProviderModule[] All() =>
[
    new McpServiceProvider(),
    new AppServiceProvider(),
];
```

Register a server in a module, and map it in `routes/ApiRoutes.cs`:

```csharp
// app/Modules/Orders/OrdersModule.cs
services.AddMcpServer("orders", server => server
    .Instructions("Look up and cancel customer orders.")
    .Json(OrdersJson.Default)
    .Guard("jwt")
    .Tool<FindOrderTool>()
    .Resource<OrderResource>()
    .Prompt<SummarizeOrderPrompt>());
```

```csharp
// routes/ApiRoutes.cs
using Larasharp.Framework.Mcp.Endpoints;

app.MapControllers();
app.MapMcpServer("/mcp/orders", "orders");
```

Call `AddMcpServer` and `MapMcpServer` once for each server.
Servers in one application are separate: each has its own primitives, guards, scopes and route.
Map servers at the root and not inside a route group, so that the OAuth metadata address matches the route.
A server without `Guard` is open to everyone who can reach the route.
Outside local development and tests, the application logs a warning at startup that names each such server.
Call `AllowAnonymous()` on the server when public access is intended, which silences the warning.

## Tools

Generate a tool with `make:mcp-tool Orders FindOrder`.
The generator creates the tool, its input record, its validator and its JSON context in `app/Modules/Orders/Mcp/`.
Register the tool in `AddMcpServer`, because nothing is discovered by scanning.

```csharp
internal sealed record FindOrderInput([property: Description("The order number.")] string OrderNumber);

internal sealed record FindOrderOutput(string OrderNumber, OrderStatus Status);

[JsonSerializable(typeof(FindOrderInput))]
[JsonSerializable(typeof(FindOrderOutput))]
internal sealed partial class OrdersJson : JsonSerializerContext;

internal sealed class FindOrderInputValidator : Validator<FindOrderInput>
{
    protected override void Rules(RuleBuilder<FindOrderInput> rules) =>
        rules.Field(input => input.OrderNumber, "required|max:20");
}

[McpTool("find-order", "Finds one order by its number.", ReadOnly = true, OpenWorld = false)]
internal sealed class FindOrderTool(OrderRepository orders) : McpStructuredTool<FindOrderInput, FindOrderOutput>
{
    protected override async Task<McpStructuredResult<FindOrderOutput>> HandleAsync(
        FindOrderInput input, McpRequest request, CancellationToken cancellationToken)
    {
        var order = await orders.FindAsync(input.OrderNumber, cancellationToken);
        return order is null
            ? McpResult.Error($"No order has the number {input.OrderNumber}.")
            : new FindOrderOutput(order.Number, order.Status);
    }
}
```

Every call creates the tool from the service scope of that call, so constructor injection works as in a controller.

- Inherit `McpTool<TInput>` to return text, images or several content blocks through `McpResult`.
- Inherit `McpStructuredTool<TInput, TOutput>` to return a typed record with an output schema.
- Use `McpNoInput` as the input of a tool without arguments.
- Return `McpResult.Error(...)` for a failure that the model can correct.

`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld` and `Title` become the tool annotations.
`Destructive` and `OpenWorld` default to true, as the protocol does, so set them to false when that is accurate.
Annotations are hints for the client and never protect anything.

### Input and validation

The input schema comes from the source-generated JSON metadata and the rules of the registered validator.
Field names use snake_case, unknown fields are refused, and `max:20` becomes `maxLength: 20`, as in the [OpenAPI contract](openapi.md).
Add `[property: Description("...")]` to explain an argument to the model.

An input record with properties needs a registered validator.
The application fails its preflight check when a validator or JSON metadata is missing, instead of skipping the rules.
Input records cannot use `PatchField<T>` or contain themselves.
A record may use the same type for several properties.
`Ulid`, `UlidId<T>`, `EntityId<T>` and `LegacyId<T>` properties get an exact schema, and an invalid ID is refused with the name of its field.

The schema marks a field as required only when a call without it fails.
A `required` rule makes a field mandatory.
Without that rule a client may leave out a field, even when its type is not nullable.
The field then has the default value of its type: null for a string or record, 0 for a number and false for a boolean.
Add `required` to every field the handler needs, including the fields of nested records.
A C# `required` property of a nested record is mandatory too.

Invalid input returns a tool error that names each field, so the model can correct the call:

```json
{"content":[{"type":"text","text":"The given data was invalid.\norder_number: The order number field is required."}],"isError":true}
```

### Progress and cancellation

Call `request.ReportProgressAsync(value, total, message, cancellationToken)` in a long tool.
It does nothing when the client did not ask for progress.
Pass the `cancellationToken` to every slow operation.
It is canceled when the client cancels the call or closes the connection.

## Resources

A resource has a fixed URI or a template with `{name}` variables:

```csharp
[McpResource("orders://orders/{number}", "order", "One order.", MimeType = "text/plain")]
internal sealed class OrderResource(OrderRepository orders) : McpResource
{
    protected override async Task<McpContent?> ReadAsync(McpRequest request, CancellationToken cancellationToken)
    {
        var order = await orders.FindAsync(request.Variable("number"), cancellationToken);
        return order is null ? null : McpContent.Text(order.Summary);
    }
}
```

Return null when the resource does not exist.

Several resources can match one URI, and the most specific one the caller may use answers:

1. A fixed URI comes before every template.
2. A template with more literal characters comes before one with fewer.
3. Templates with equally many literal characters are tried in alphabetical order.

A resource the caller may not use is skipped, as if it did not exist.
When the chosen resource returns null, the answer is "not found", and no other resource is tried.

Return `McpContent.Bytes(...)` for binary content.
A variable never matches `/`, `?` or `#`, but its decoded value can contain them.
Variables come from the client and have no validator, so check them.
Call `request.Variable<Ulid>("id")` to read a variable as a type that can parse text, such as a typed ID, a `Guid` or an `int`.
An address with an invalid value then answers "not found".

## Prompts

```csharp
[McpPrompt("summarize-order", "Summarizes an order for a customer.")]
internal sealed class SummarizeOrderPrompt : McpPrompt<SummarizeOrderInput>
{
    protected override Task<McpPromptResult> HandleAsync(
        SummarizeOrderInput input, McpRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(McpPromptResult.User($"Summarize order {input.OrderNumber}.").ThenAssistant("Certainly."));
}
```

Prompt input follows the rules of tool input.
Clients send every prompt argument as a string, and the package converts numbers, booleans and enum names.
Prompt input cannot have list or object properties, and the preflight check refuses them.

## Callers and authorization

`Guard("jwt", "api-key")` tries the named [guards](authentication.md) in order and refuses a caller that none accepts.
The user is then available as `request.User`, and to every service that uses `IAuthManager` or `IGate`.

Restrict one primitive in three ways, which all have to pass:

- `Ability = "orders.cancel"` on the attribute checks a [gate ability](authorization.md).
- `Scopes = ["orders:write"]` on the attribute requires OAuth scopes, so the server needs `OAuth(...)`.
- Overriding `AuthorizeAsync(McpRequest, CancellationToken)` runs any other check.
  Return false or throw a "forbidden" error to refuse the caller.

A primitive that the caller may not use is absent from lists.
A call to it gets the same answer as a call to a name that does not exist.
The exception is a missing OAuth scope over HTTP, which answers 403 so that the client can ask for the scope.
For a resource URI that several resources match, the 403 comes only when the token covers none of them.
Lists run these checks for each primitive, so keep `AuthorizeAsync` fast.
Authorize access to a single record inside the handler, with `IGate`.

## OAuth

`OAuth` makes a server an OAuth protected resource.
It works with any authorization server, also with [the one in this application](#use-the-oauth-server-of-this-application).

```csharp
services.AddMcpServer("orders", server => server
    .Guard("oauth")
    .OAuth(oauth => oauth
        .AuthorizationServer("https://auth.example.com")
        .Scopes("orders:read"))
    .Tool<FindOrderTool>());
```

Set `APP_URL`, because the resource identifier is `APP_URL` plus the route.
Call `Resource("https://...")` when the public address differs.
Each mapped server needs its own path there, because the path decides the metadata address.
For `/mcp/orders` the package publishes `/.well-known/oauth-protected-resource/mcp/orders`:

```json
{"resource":"https://shop.example.com/mcp/orders","authorization_servers":["https://auth.example.com"],"bearer_methods_supported":["header"],"scopes_supported":["orders:read"]}
```

- A missing or invalid token gets 401 with `WWW-Authenticate: Bearer resource_metadata="...", scope="orders:read"`.
- A valid token without a needed scope gets 403 with `error="insufficient_scope"` and every scope the call needs.

The guard validates the token, and must check the signature or introspect it, the issuer, the expiry and the revocation.
It returns a `ClaimsPrincipal` with these claims:

- `ClaimTypes.NameIdentifier` or `sub`: the user.
- `aud`: one claim for each audience, of which one must equal the resource identifier.
- `scope` or `scp`: the granted scopes, separated by spaces or as separate claims.

The package then refuses a token that was issued for another resource.
Without this check, a token for a different service would open the server.
Use `ValidateAudience` and `ReadScopesWith` when the claims have another form.

### Use the OAuth server of this application

The [`Larasharp.OAuth`](oauth.md) package can issue the tokens for an MCP server in the same application.
Register the address of the MCP server as a resource, together with the address of its metadata:

```csharp
// bootstrap/Providers.cs
new OAuthServiceProvider(oauth =>
{
    oauth.Scope("orders:read", "Read your orders");
    oauth.Resource(
        "https://shop.example.com/mcp/orders",
        metadataUrl: new Uri("https://shop.example.com/.well-known/oauth-protected-resource/mcp/orders"));
}),
new McpServiceProvider(),
```

Then use the `oauth` guard, and name the issuer as the authorization server:

```csharp
services.AddMcpServer("orders", server => server
    .Guard("oauth")
    .OAuth(oauth => oauth
        .AuthorizationServer("https://shop.example.com")
        .Scopes("orders:read"))
    .Tool<FindOrderTool>());
```

The resource must equal the `resource` value in the metadata of the MCP server, and the authorization server must equal `OAUTH_ISSUER`.
Define every scope that the server or its primitives use with `oauth.Scope(...)`.
The guard already checks everything listed above, and its claims need no conversion.
With [`Larasharp.Tenancy`](tenancy.md#oauth), both addresses use the hostname of the request, so each tenant has its own server.
A tenant without a hostname cannot use an MCP server with OAuth.

## HTTP

Every request passes through the usual middleware, so [request context](context.md), [logging](logging.md) and [rate limits](http.md#rate-limits) apply.
MCP routes count against the `api` limit and accept bodies up to `HttpOptions.MaxRequestBodyBytes`.
Change either one for a single route:

```csharp
app.MapMcpServer("/mcp/orders", "orders")
    .WithMetadata(new ThrottleAttribute("mcp"), new RequestSizeLimitAttribute(256 * 1024));
```

A request with an `Origin` header must come from the origin of `APP_URL` or from one listed in `AllowedOrigins(...)`.
Any other origin gets 403, which protects local servers against DNS rebinding.
Clients that are not browsers send no `Origin` header.
The framework has no CORS support, so a browser client on another origin also needs CORS middleware in the application.

### Several application servers

The HTTP transport is stateless.
Any instance can answer any request, without sticky sessions or a shared store.
A stateless server has these limits:

- It cannot send messages outside a request, such as notices that a list or a resource changed.
- It cannot ask the client for input, a model completion or its roots.
- It does not support resource subscriptions or resuming an interrupted response.

Store anything that has to outlive a call in the database or the cache.

## Stdio

A local client can start the application as a child process:

```json
{"mcpServers":{"orders":{"command":"/srv/shop/Shop.App","args":["mcp:serve","orders"]}}}
```

`mcp:serve` writes only protocol messages to standard output.
Console logs and `Console.Write` go to standard error.
Start the published binary, because `dotnet run` can print build messages to standard output.

Guards and scopes do not apply to stdio, because the operating system user already controls the process.
Call `StdioOnly()` on a server that is never mapped to a route.
`MapMcpServer` then refuses the server, and its primitives may declare scopes without `OAuth(...)`.
Calls act as a guest, unless the server sets a user:

```csharp
server.LocalUser((services, cancellationToken) => LocalOperator.FindAsync(services, cancellationToken))
```

Abilities and `AuthorizeAsync` still apply to that user.

## Commands

- `mcp:list` shows every server with its tools, resources, prompts, abilities and scopes.
- `mcp:serve {server?}` serves one server over stdio.
- `make:mcp-tool`, `make:mcp-resource` and `make:mcp-prompt` take a module and a name.

Lists are sorted by name and split into pages of 50 entries, which `PageSize(...)` changes.

## Errors, logs and telemetry

An unhandled exception goes to the exception reporter with the names of the server and the primitive.
The client receives only the generic server error message.

Each call writes one log line in the `Larasharp.Mcp` category with the method, primitive, server, outcome and duration.
Arguments, results and resource URIs are never logged, because they can hold personal data.
For the same reason the package turns off the SDK's own logs below the warning level.
Do not lower the `ModelContextProtocol` log level in production, because the SDK then logs whole messages.

The SDK also has its own trace source, `Experimental.ModelContextProtocol`.
Its spans record resource URIs, which can hold personal data.
Do not add that source to your telemetry in production, unless your trace storage may hold such data.

The [telemetry](telemetry.md) source and meter are both named `Larasharp.Mcp`.

## Testing

`Larasharp.Framework.Mcp.Testing` calls a server in process, with the real binding, validation and authorization:

```csharp
await using var app = TestApplication.Create()
    .ConfigureServices(services =>
    {
        new AuthorizationServiceProvider().Register(services);
        new ValidationServiceProvider(typeof(OrdersModule).Assembly).Register(services);
        new McpServiceProvider().Register(services);
        new OrdersModule().Register(services);
    })
    .Build();

var orders = app.Services.Mcp("orders").ActingAs("ada", "manager");

(await orders.CallToolAsync("find-order", """{"order_number":"A-1"}"""))
    .AssertOk()
    .AssertStructured("""{"order_number":"A-1","status":"in_transit"}""");
```

- `ReadResourceAsync`, `GetPromptAsync`, `ListToolsAsync`, `ListResourcesAsync` and `ListPromptsAsync` cover the other calls.
- `WithScopes(...)` tests a caller with those OAuth scopes.
  A server with `OAuth` refuses every call until the test grants the scopes that the server requires.
- `AssertError` expects a tool error, and `AssertRefused` expects a call that never reached the handler.
- `Exception` holds the original exception when the server failed, and a failed assertion prints it.

The in-process client skips HTTP, so guards, origins and limits need an HTTP test.
Use `BuildHttpAsync()` with `MapRoutes(routes => routes.MapMcpServer("/mcp", "orders"))` for those.
