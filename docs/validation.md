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

## Form Request lifecycle

Subclass `RequestValidatorBase<T>` (an `AbstractValidator<T>` discovered automatically by `ValidationServiceProvider`) to use Form Request lifecycle hooks:

- `AuthorizeAsync(value, httpContext, ct)` runs first and throws HTTP 403 (`AuthorizationFailureMessage`) when it returns `false`.
- `PrepareAsync(value, ct)` normalizes or mutates input before rules execute.
- `StopOnFirstFailure = true` stops validating all remaining rules and fields after the first failure; `RuleFor(x => x.Email).Bail()` stops remaining rules on one field.
- `AfterAsync(value, errors, ct)` adds cross-field or async errors via `errors.Add("field", "message")`.
- `PassedValidationAsync(value, httpContext, ct)` runs only when authorization, rules, and `AfterAsync` all succeed.

## Larasharp rules

Import `Larasharp.Framework.Validation` to use built-in rules alongside FluentValidation's rules:

- Collection and dictionary rules (`CollectionRules`): `MaxItems`, `MinItems`, `ExactItems`, `ItemsBetween`, `UniqueItems`, `Contains`, `DoesntContain`, `HasAnyKey` (`in_array_keys`), `HasAllKeys` (`required_array_keys`).
- Format and string rules (`FormatRules`): `Url(requireHttps)` / `Url(params string[] schemes)`, `ActiveUrlAsync`, `Uuid()` / `Uuid(version)`, `Ulid`, `IpAddress`, `Ipv4`, `Ipv6`, `Alpha(asciiOnly?)`, `AlphaNumeric(asciiOnly?)`, `AlphaDash(asciiOnly?)`, `Ascii`, `Lowercase`, `Uppercase`, `HexColor`, `MacAddress`, `Json`, `Timezone`, `StartsWith`, `DoesntStartWith`, `EndsWith`, `DoesntEndWith`, `NotMatches`.
- Value, acceptance, comparison, and async rules (`ValueRules`): `Bail`, `In`, `NotIn`, `InCollection` (`in_array`), `Accepted`, `AcceptedIf`, `Declined`, `DeclinedIf`, `BooleanValue`, `Confirmed`, `Same`, `Different`, `Prohibited`, `ProhibitedIf`, `ProhibitedUnless`, `ProhibitedIfAccepted`, `ProhibitedIfDeclined`, `Prohibits`, `ExistsAsync`, `UniqueAsync`.
- Presence and conditional requirement rules (`PresenceRules`): `Filled`, `Present`, `PresentIf`, `PresentUnless`, `PresentWith`, `PresentWithAll`, `Missing`, `MissingIf`, `MissingUnless`, `MissingWith`, `MissingWithAll`, `RequiredIf`, `RequiredUnless`, `RequiredWith`, `RequiredWithAll`, `RequiredWithout`, `RequiredWithoutAll`, `RequiredIfAccepted`, `RequiredIfDeclined`.
- Numeric and digit rules (`NumericRules`): `MultipleOf`, `DecimalPlaces`, `Digits`, `DigitsBetween`, `MinDigits`, `MaxDigits`, `Numeric`, `WholeNumber`.
- Date and time rules (`DateRules` & `DateRule<T, TDate>`, using `TimeProvider`): `ValidDate`, `DateFormat`, `Date(d => d.After(...).AfterOrEqual(...).Before(...).BeforeOrEqual(...).EqualTo(...).Between(...).Today().BeforeToday().BeforeOrEqualToday().AfterToday().AfterOrEqualToday().Past().Future())`.
- File and image rules (`FileRules` on `IFormFile`): `UploadedFile`, `MinFileSize`, `MaxFileSize`, `ExactFileSize`, `FileSizeBetween`, `Extensions`, `Mimes`, `MimeTypes`, `ImageFile(allowSvg?)` (header magic bytes), `ImageDimensions` (`Width`, `Height`, `MinWidth`, `MaxWidth`, `MinHeight`, `MaxHeight`, `Ratio`).

`Mimes` and `MimeTypes` detect the MIME type from the uploaded bytes, never from the client-supplied `Content-Type`.
Detection covers images (JPEG, PNG, GIF, WebP, BMP, AVIF, SVG), PDF, ZIP, DOCX, XLSX, PPTX, GZIP, legacy Office (OLE2), MP3, WAV, MP4, WebM, HTML, XML, JSON, CSV, and plain text.
Empty files and unrecognized bytes always fail.
The declared `Content-Type` only picks between formats the bytes cannot tell apart: `application/msword`, `application/vnd.ms-excel`, or `application/vnd.ms-powerpoint` for an OLE2 file, and `text/csv` for plain text.
`Mimes` throws `ArgumentException` for an extension it cannot detect; use `Extensions` or `MimeTypes` for those.
- Password rules (`PasswordRules` & `PasswordRule`): `Password(p => p.Min(8).Letters().MixedCase().Numbers().Symbols())`, `PasswordRule.SetDefaults` / `PasswordRule.UseDefaults`, `CurrentPasswordAsync`.

`ExistsAsync`, `UniqueAsync`, `ActiveUrlAsync`, and `CurrentPasswordAsync` accept async delegates so `Larasharp.Validation` stays decoupled from database, DNS, and authentication drivers.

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
