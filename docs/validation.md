# Validation

`Larasharp.Validation` integrates FluentValidation with the HTTP pipeline, OpenAPI contract generation, `PatchField<T>` partial updates, and `lang/en/http-validation.json` error messages.

## Discovery and setup

`ValidationServiceProvider` scans one or more assemblies for concrete `IValidator` types, registers each validator once per scope, and rejects duplicate validators for the same request type.
Every controller action taking a complex request model requires a registered `IValidator<T>`, and startup fails when one is missing.
Every built-in FluentValidation 12 rule and every Larasharp rule resolves its template from `lang/en/http-validation.json` with no fallback, verified at startup by `ValidationPreflightCheck`.
Property names honor `[JsonPropertyName]` first and otherwise use `snake_case`.

## Programmatic validation

Inject `IRequestValidator` to run the same FluentValidation rules and `PatchField<T>` non-null checks outside MVC controllers (Minimal APIs, queue jobs, or CLI commands):

```csharp
var errors = await validator.ValidateAsync(command, cancellationToken);
await validator.ValidateOrThrowAsync(command, cancellationToken);
```

`ValidateOrThrowAsync` throws `HttpException.Validation` (HTTP 422) when any rule fails.

## PatchField<T>

`PatchField<T>` distinguishes an omitted field (`IsSet == false`), an explicit `null` (`IsSet == true, Value == null`), and a replacement value.
Use `PatchFields.Set(value)` and `PatchFields.Unset<T>()` to construct instances, and `GetValueOrDefault`, `Map`, and `Apply` to apply updates.
`PatchFieldJson.Configure` (wired automatically by `ValidationServiceProvider`) omits unset `PatchField<T>` properties on JSON serialization so round-trips preserve omission versus explicit `null`.

Declare rules with `RuleForPatch` so absent fields are automatically skipped (including value types such as `PatchField<int>`) while OpenAPI still records their bounds:

```csharp
internal sealed class UpdateWidgetValidator : AbstractValidator<UpdateWidget>
{
    public UpdateWidgetValidator()
    {
        this.RuleForPatch(x => x.Name, rule => rule.NotEmpty().MaximumLength(50));
        this.RuleForPatch(x => x.Quantity, rule => rule.InclusiveBetween(1, 1000));
    }
}
```

## Larasharp rules

Import `Larasharp.Framework.Validation` to use Laravel-style rules alongside FluentValidation's built-in rules:

- Collection rules (`CollectionRules`): `MaxItems(max)`, `MinItems(min)`, `ExactItems(count)`, `ItemsBetween(min, max)`, `UniqueItems(comparer?)`.
- Format and text rules (`FormatRules`): `Url(requireHttps: false)`, `Uuid()`, `Ulid()`, `IpAddress()`, `Ipv4()`, `Ipv6()`, `Alpha()`, `AlphaNumeric()`, `AlphaDash()`, `Lowercase()`, `Uppercase()`.
- Value and async rules (`ValueRules`): `In(...)`, `NotIn(...)`, `Prohibited()`, `ExistsAsync(...)`, `UniqueAsync(...)`.

`ExistsAsync` and `UniqueAsync` accept an async delegate so `Larasharp.Validation` stays decoupled from database drivers and pairs directly with `IDatabaseConnection.ExistsAsync`:

```csharp
RuleFor(x => x.Email).UniqueAsync(async (email, ct) =>
    !await db.ExistsAsync(SqlQuery.Format($"SELECT 1 FROM users WHERE email = {email}"), ct));
```

## OpenAPI schema mapping

`ValidationSchemaTransformer` projects unconditional and `PatchField<T>` rules into OpenAPI 3.1:

- `NotNull` and `NotEmpty` on non-patch fields map to `required` (`NotEmpty` also emits `minLength: 1` for strings and `minItems: 1` for arrays).
- `Length`, `MinimumLength`, `MaximumLength`, and `ExactLength` map to `minLength` and `maxLength`.
- `GreaterThan`, `GreaterThanOrEqual`, `LessThan`, `LessThanOrEqual`, `InclusiveBetween`, and `ExclusiveBetween` map to `minimum`, `exclusiveMinimum`, `maximum`, and `exclusiveMaximum`.
- `MinItems`, `MaxItems`, `ExactItems`, `ItemsBetween`, and `UniqueItems` map to `minItems`, `maxItems`, and `uniqueItems`.
- `EmailAddress`, `Url`, `Uuid`, `Ipv4`, and `Ipv6` map to `format` (`email`, `uri`, `uuid`, `ipv4`, `ipv6`).
- `In` maps to `enum` (intersected when chained).
- `Matches` maps to `pattern` (additional patterns are preserved under `allOf`).

`ContractBounds` treats fixed-length formats (`date`, `date-time`, `time`, `uuid`, `ipv4`, `ipv6`) as bounded; `uri` and `email` strings still require `maxLength`.
`ContractComparison` flags newly added `uniqueItems: true` on an input array as a breaking tightening change.
