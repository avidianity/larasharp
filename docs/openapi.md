# OpenAPI contract

`Larasharp.OpenApi` generates deterministic OpenAPI 3.1 JSON contracts, maps validation and pagination rules into schemas, checks input bounds, and detects breaking changes against released snapshots.
The package does not ship a documentation UI.
Applications control their own OpenAPI JSON route, authentication, and any external viewer UI they choose.

## Configuration

Configure the document in `config/OpenApiConfig.cs` with `OpenApiSettings`.
The default document name is `api` and its version label is `current`.
Neither value creates an HTTP route automatically.

```csharp
internal static OpenApiSettings Document { get; } = new("partners", "2027-04")
{
    Title = "Partner API",
    RegisterInHttpHost = true,
    Configure = options => options.ShouldInclude = description =>
        description.RelativePath?.StartsWith("partners/", StringComparison.Ordinal) == true,
};
```

Set `RegisterInHttpHost = true` when serving the JSON document from an HTTP controller or endpoint.
Call `PublishedContract.PublishAsync(HttpContext.RequestServices, HttpContext.RequestAborted)` (or pass an explicit document name) and return the JSON string with `application/json`.
The published document includes `info.x-build-version` from `HttpOptions.BuildVersion`.

## Schema conventions

`ValidationSchemaTransformer` reflects FluentValidation and Larasharp rules into request schemas: `required`, `minLength`, `maxLength`, `minimum`, `maximum`, `exclusiveMinimum`, `exclusiveMaximum`, `multipleOf`, `pattern`, `allOf` secondary patterns, `format`, `enum`, `minItems`, `maxItems`, `uniqueItems`, and `additionalProperties: false`.
Conditional rules never mark a field required.
`PatchField<T>` properties unwrap to their inner schema with matching nullability, including inside lists and dictionaries.
`PageQuery` operations declare `per_page` (`1..PageQuery.MaxPerPage`) and `cursor` (`maxLength: PageQuery.MaxCursorLength`).
`OffsetPageQuery` operations declare `page` (`1..int.MaxValue`) and `per_page` (`1..PageQuery.MaxPerPage`).

## Snapshot generation and checks

Run contract commands through the CLI:

```text
contract:generate [file]
contract:check [--snapshot file] [--released file]
```

Both `--snapshot=file` and `--released=file` syntax are supported.
`contract/openapi.json` uses sorted keys, sorted `required` arrays, LF line endings, no `servers`, and no build version.

`ContractBounds.Check` checks `query`, `header`, and `cookie` parameters plus every request body media type (`application/json`, `multipart/form-data`, `text/plain`, `text/toon`, etc.) and fails any string without `maxLength`, array without `maxItems`, or number without both lower and upper bounds.
Enums and fixed formats (`binary`, `date`, `date-time`, `time`, `uuid`, `ipv4`, `ipv6`) count as bounded.
`Ulid` properties, `Ulid` parameters, and the `ulid` validation rule project as `type: "string"` with `minLength: 26`, `maxLength: 26`, and a case-insensitive Crockford Base32 pattern, so they count as bounded automatically.

`ContractComparison.Compare` resolves path-item parameters and component `$ref` entries and fails removals, incompatible type/format/enum changes, tightened bounds (including `allOf` patterns and `multipleOf`), newly required inputs, and outputs no longer always returned.
Backward-compatible additions pass.

## Programmatic use in tests

`Contract`, `ContractBounds`, `ContractComparison`, `ContractIssue`, `ContractIssueKinds`, and `PublishedContract` are public APIs so consuming applications can assert contract freshness, bounds, and compatibility directly in automated tests.
