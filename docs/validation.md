# Validation

`Larasharp.Validation` provides a Laravel 13 validation API integrated with the HTTP pipeline, OpenAPI 3.1 contract generation, `PatchField<T>` partial updates, and `lang/en/http-validation.json` error messages.

## Discovery and setup

`ValidationServiceProvider` scans one or more assemblies for concrete `IValidator` types, registers each validator once per scope, and rejects duplicate validators for the same request type.
Every controller action taking a complex request model requires a registered validator, and startup fails when one is missing.
Most validation rules resolve their message template from `lang/en/http-validation.json`, verified at startup by `ValidationPreflightCheck` (type-guard rules such as `string` and `list` emit built-in messages).
`ValidationPreflightCheck` also inspects nested rules inside `Each`, `Rule.ForEach`, and `Rule.AnyOf` to verify that required services such as `IDatabaseRuleChecker` and `ICurrentPasswordVerifier` are registered before the application starts.
Property names honor `[JsonPropertyName]` first and otherwise use `snake_case`.

Scaffold a new validator with the application CLI (the generated validator targets a matching `<Name>Request` DTO in the module's `Http/Requests` namespace):

```bash
dotnet run --project app -- make:validator Billing CreateInvoice
```

## Form Request validators (`Validator<T>`)

Subclass `Validator<T>` to define strongly typed request validation with Laravel 13 syntax and zero `FluentValidation` imports:

```csharp
using Larasharp.Framework.Validation;

internal sealed class CreateOrderValidator : Validator<CreateOrderRequest>
{
    public CreateOrderValidator() => StopOnFirstFailure = false;

    protected override ValueTask<bool> AuthorizeAsync(
        CreateOrderRequest input,
        HttpContext? httpContext,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(httpContext?.User.Identity?.IsAuthenticated ?? true);

    protected override ValueTask PrepareForValidationAsync(
        CreateOrderRequest input,
        CancellationToken cancellationToken)
    {
        input.Email = input.Email.Trim().ToLowerInvariant();
        return ValueTask.CompletedTask;
    }

    protected override void Rules(RuleBuilder<CreateOrderRequest> rules) =>
        rules.Field(x => x.Email, ["required", "email:rfc", Rule.Unique("users", "email")])
            .Field(x => x.Status, [Rule.Required(), Rule.Enum<OrderStatus>()])
            .Field(x => x.Tags, "required|min:1|max:10")
            .Each(x => x.Tags, "min:2|max:32")
            .Each(x => x.Items, item => item
                .Field(i => i.Sku, "required|alpha_dash|max:40")
                .Field(i => i.Quantity, "required|between:1,100"))
            .Patch(x => x.Note, "min:3|max:500")
            .When(x => x.RequiresShipping, nested => nested
                .Field(x => x.ShippingAddress, "required|max:200"));

    protected override IReadOnlyDictionary<string, string> Messages() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["email.unique"] = "That email address is already registered.",
        };

    protected override IReadOnlyDictionary<string, string> Attributes() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["email"] = "email address",
        };

    protected override ValueTask AfterAsync(
        CreateOrderRequest input,
        ValidationErrors errors,
        CancellationToken cancellationToken)
    {
        if (input.TotalCents > 1_000_000 && string.IsNullOrWhiteSpace(input.ApprovalCode))
        {
            errors.Add("approval_code", "High-value orders require an approval code.");
        }

        return ValueTask.CompletedTask;
    }

    protected override ValueTask PassedValidationAsync(
        CreateOrderRequest input,
        HttpContext? httpContext,
        CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;
}
```

### Lifecycle order

1. `AuthorizeAsync(input, httpContext, ct)` runs first and throws HTTP 403 (`AuthorizationFailureMessage`) when it returns `false`.
2. `PrepareForValidationAsync(input, ct)` normalizes or mutates input before rules execute.
3. `Rules(rules)` executes every declared field, collection, patch, and conditional rule.
4. `AfterAsync(input, errors, ct)` runs after standard rules so cross-field or async checks can append errors via `errors.Add("field", "message")`.
5. `PassedValidationAsync(input, httpContext, ct)` runs only when authorization, rules, and `AfterAsync` all succeed.

Set `StopOnFirstFailure = true` in the constructor to stop validating remaining rules and fields after the first failure.
Use `"bail"` or `Rule.Bail()` on a single field to stop remaining rules on that field after its first failure.

### Rule builder helpers

- `rules.Field(x => x.Prop, spec)` validates a standard property.
- `rules.Patch(x => x.Prop, spec)` validates a `PatchField<T>` property only when `IsSet` is `true`, while still projecting its bounds to OpenAPI 3.1.
- `rules.Each(x => x.Items, spec)` validates every scalar item in a collection.
- `rules.Each(x => x.Items, item => ...)` validates every complex object item in a collection with a nested `ItemRuleBuilder<T, TItem>`.
- `rules.When(predicate, thenRules, otherwiseRules?)` applies nested rules conditionally based on the request model.

## Pipe syntax, `Rule.*` builders, and mixing both

Every `RuleSpec` accepts pipe-delimited strings, fluent `Rule.*` descriptors, or an array mixing both:

```csharp
rules.Field(x => x.Username, "bail|required|string|alpha_dash:ascii|min:3|max:30")
    .Field(x => x.Password, [Rule.Required(), Rule.Password().Min(12).MixedCase().Numbers().Symbols().Uncompromised()])
    .Field(x => x.Avatar, ["nullable", Rule.Image().Max(2048), Rule.Dimensions().MinWidth(100).MaxWidth(2000)])
    .Field(x => x.Code, [Rule.AnyOf("uuid", "ulid")]);
```

## Dynamic validation (`DynamicValidator.Make`)

Use `DynamicValidator.Make(...)` to validate arbitrary dictionaries, webhooks, CLI inputs, or dynamic payloads without defining a request class:

```csharp
var result = await DynamicValidator.Make(
    data: new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["email"] = "ada@example.com",
        ["tags"] = new[] { "urgent", "vip" },
        ["extra"] = "ignored",
    },
    rules: new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
    {
        ["email"] = "required|email|max:255",
        ["tags"] = "required|array|min:1|max:5",
        ["tags.*"] = "string|min:2|max:20",
    },
    services: serviceProvider).CheckAsync(cancellationToken);

if (result.Fails)
{
    return Results.UnprocessableEntity(result.Errors);
}

var validated = result.Validated(); // Contains only validated keys ("email" and "tags")
```

Call `ValidateAsync` instead of `CheckAsync` to return `Validated()` directly or throw `HttpException.Validation` (HTTP 422) on failure.
`Validated()` excludes unvalidated keys and any fields filtered by `exclude`, `exclude_if`, `exclude_unless`, `exclude_with`, or `exclude_without`.

## Programmatic validation

Inject `IRequestValidator` to run registered `Validator<T>` classes outside MVC controllers (Minimal APIs, queue jobs, or CLI commands):

```csharp
var errors = await validator.ValidateAsync(command, cancellationToken);
await validator.ValidateOrThrowAsync(command, cancellationToken);
```

`ValidateOrThrowAsync` throws `HttpException.Validation` (HTTP 422) when any rule fails.

## `PatchField<T>`

`PatchField<T>` distinguishes an omitted field (`IsSet == false`), an explicit `null` (`IsSet == true, Value == null`), and a replacement value.
Use `PatchFields.Set(value)` and `PatchFields.Unset<T>()` to construct instances, and `GetValueOrDefault`, `Map`, and `Apply` to apply updates.
`PatchFieldJson.Configure` (wired automatically by `ValidationServiceProvider`) omits unset `PatchField<T>` properties on JSON serialization so round-trips preserve omission versus explicit `null`.

## Raw SQL database rules (`Rule.Exists` and `Rule.Unique`)

Larasharp has no ORM models, so `exists` and `unique` execute parameterized raw SQL queries through `IDatabaseRuleChecker` (implemented by `DatabaseRuleChecker` on top of `IDatabaseConnection`).
Unlike Laravel's `connection.table` string syntax, a dotted table name in Larasharp always means `schema.table` (for example, `"public.users"` or `"billing.invoices"`).
To target a named database connection, call `.Connection("reporting")` on the fluent builder instead.

```csharp
rules.Field(x => x.Email, [
    Rule.Unique("public.users", "email")
        .Connection("primary")
        .Ignore(currentUserId, "id")
        .Where("tenant_id", tenantId)
        .WhereNot("role", "guest")
        .WhereNotNull("verified_at")
        .WithoutTrashed(),
]);

rules.Field(x => x.AccountId, [
    Rule.Exists("billing.accounts", "id")
        .Where("status", AccountStatus.Active)
        .WhereNull("deleted_at"),
]);
```

Pipe-delimited string syntax supports extra column conditions as trailing `column,value` pairs (with `!value` for inequality, `NULL` for `IS NULL`, and `NOT_NULL` for `IS NOT NULL`):

```csharp
rules.Field(x => x.Email, "exists:users,email,tenant_id,10,role,!guest,deleted_at,NULL,verified_at,NOT_NULL");
```

`DatabaseRuleChecker` always routes checks to the write connection (`OnWrite()`), joins ambient `TransactionAsync` or `WithContextAsync` scopes using nested savepoints so cast errors never abort the outer transaction, formats enum clause values using their underlying numeric value, and rethrows cast errors caused by an invalid ignore or clause argument instead of failing open.

## Service contracts

Larasharp decouples validation rules from infrastructure drivers via five contracts in `Larasharp.Framework.Validation.Contracts`:

- `IDatabaseRuleChecker`: executes `exists` and `unique` queries (`DatabaseRuleChecker` is registered automatically by `BootstrapServiceProvider`).
- `ICurrentPasswordVerifier`: verifies `current_password` and `current_password:guard` against the authenticated user's stored password hash.
- `IPasswordBreachChecker`: checks `Rule.Password().Uncompromised()` against k-anonymity breach data (`HibpPasswordBreachChecker` is registered by default and fails open on network outages).
- `IDnsRecordChecker`: verifies DNS host resolution for `active_url` and `email:dns` (`SystemDnsRecordChecker` is registered by default using `Dns.GetHostEntryAsync`).
- `ICustomRule`: implements reusable synchronous or asynchronous custom rules via `Rule.Custom(new MyRule())`, `Rule.Custom((attr, val, fail) => ...)`, or `Rule.CustomAsync(async (attr, val, fail, ct) => ...)`.

## Complete Laravel 13 rule reference

| Category | Rules |
| --- | --- |
| Flow & Control | `bail`, `nullable`, `sometimes`, `exclude`, `exclude_if`, `exclude_unless`, `exclude_with`, `exclude_without`, `Rule.When(...)`, `Rule.AnyOf(...)`, `Rule.ForEach(...)` |
| Presence & Required | `required`, `required_if`, `required_unless`, `required_with`, `required_with_all`, `required_without`, `required_without_all`, `required_if_accepted`, `required_if_declined`, `filled`, `present`, `present_if`, `present_unless`, `present_with`, `present_with_all`, `missing`, `missing_if`, `missing_unless`, `missing_with`, `missing_with_all`, `prohibited`, `prohibited_if`, `prohibited_unless`, `prohibited_if_accepted`, `prohibited_if_declined`, `prohibits` |
| Types & Acceptance | `accepted`, `accepted_if`, `declined`, `declined_if`, `boolean`, `boolean:strict`, `string`, `integer`, `numeric`, `array`, `list` |
| Size & Comparisons | `min`, `max`, `size`, `between`, `gt`, `gte`, `lt`, `lte`, `decimal`, `digits`, `digits_between`, `min_digits`, `max_digits`, `multiple_of`, `same`, `different`, `confirmed` |
| Sets & Collections | `in`, `not_in`, `in_array`, `in_array_keys`, `required_array_keys`, `distinct` (`strict`, `ignore_case`), `contains`, `doesnt_contain`, `Rule.Enum<TEnum>()` (`Only`, `Except`) |
| Strings & Formats | `email` (`rfc`, `strict`, `dns`, `spoof`, `filter`, `filter_unicode`), `url` (optional schemes), `active_url`, `uuid` (optional version `1`-`8`), `ulid`, `ip`, `ipv4`, `ipv6`, `mac_address`, `hex_color`, `json`, `timezone`, `alpha`, `alpha_num`, `alpha_dash` (each supports `:ascii`), `ascii`, `lowercase`, `uppercase`, `starts_with`, `doesnt_start_with`, `ends_with`, `doesnt_end_with`, `regex`, `not_regex`, `encoding` |
| Dates & Times | `date`, `date_format`, `date_equals`, `after`, `after_or_equal`, `before`, `before_or_equal`, `Rule.Date()` (`Format`, `After`, `AfterOrEqual`, `Before`, `BeforeOrEqual`, `Equals`, `Between`, `Today`, `BeforeToday`, `BeforeOrEqualToday`, `AfterToday`, `AfterOrEqualToday`) |
| Files & Images | `file`, `image` (`image:allow_svg`), `mimes`, `mimetypes`, `extensions`, `dimensions` (`width`, `height`, `min_width`, `max_width`, `min_height`, `max_height`, `ratio`), `Rule.File()` (`Min`, `Max`, `Between`, `Size`, `Types`, `Extensions`, `Encoding`), `Rule.Image()` (`AllowSvgFiles`), `Rule.Dimensions()` |
| Passwords & Auth | `Rule.Password()` (`Min`, `Letters`, `MixedCase`, `Numbers`, `Symbols`, `Uncompromised`), `current_password` |
| Database & Custom | `exists`, `unique`, `Rule.Exists(...)`, `Rule.Unique(...)`, `Rule.Custom(...)`, `Rule.CustomAsync(...)` |

`mimes` and `mimetypes` detect the MIME type from uploaded file header bytes rather than the client-supplied `Content-Type`.
Detection covers images (JPEG, PNG, GIF, WebP, BMP, AVIF, SVG), PDF, ZIP, DOCX, XLSX, PPTX, GZIP, legacy Office (OLE2), MP3, WAV, MP4, WebM, HTML, XML, JSON, CSV, and plain text.
Empty files and unrecognized bytes always fail.

## OpenAPI 3.1 schema mapping

`ValidationSchemaTransformer` projects unconditional rules, `Patch(...)` rules, and `Each(...)` item rules into OpenAPI 3.1:

- `required` on non-patch fields maps to `required` (and emits `minLength: 1` for strings and `minItems: 1` for arrays).
- `min`, `max`, `size`, and `between` map to `minLength`/`maxLength` on required strings, `minimum`/`maximum` on numbers (`min`, `max`, `between`), and `minItems`/`maxItems` on arrays (optional strings skip empty strings conditionally, so `min`, `size`, and `between` on optional strings omit schema bounds).
- `multiple_of` maps to numeric `multipleOf` (`gt`, `gte`, `lt`, and `lte` compare against another field and do not project static schema bounds).
- `distinct` maps to `uniqueItems: true`.
- `email`, `url`, `uuid`, `ipv4`, and `ipv6` map to `format` (`email`, `uri`, `uuid`, `ipv4`, `ipv6`).
- `ulid` accepts both uppercase and lowercase Crockford Base32 input and maps to `minLength: 26`, `maxLength: 26`, and a case-insensitive pattern (`^[0-7][0-9A-HJKMNP-TV-Za-hjkmnp-tv-z]{25}$`).
  When calling `Rule.Unique(...).Ignore(...)` against a column other than the field's own ULID column, pass a `Ulid` value rather than a string so it binds in lowercase.
- `in` and `Rule.Enum<TEnum>()` map to `enum` (with snake_case wire names for string fields, intersected when chained).
- `regex` maps to `pattern` when no regex flags alter ECMA-262 matching semantics (additional patterns are preserved under `allOf`; flagged patterns such as `/pattern/i` omit `pattern`).
- Every validated request schema sets `additionalProperties: false`.

`ContractBounds` treats fixed-length formats (`date`, `date-time`, `time`, `uuid`, `ipv4`, `ipv6`) as bounded, while `uri` and `email` strings still require `maxLength`.
`ContractComparison` flags newly added `uniqueItems: true` on an input array as a breaking tightening change.

## Backward compatibility (`RequestValidatorBase<T>`)

Existing validators subclassing `RequestValidatorBase<T>` (or FluentValidation's `AbstractValidator<T>`) continue to work alongside `Validator<T>`.
`ValidationServiceProvider`, `IRequestValidator`, and `ValidationSchemaTransformer` support both styles seamlessly, and `Validator<T>` is the recommended base class for all new validators.
