using FluentValidation;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Feature.Http;
using Larasharp.Tests.Support.Http;
using System.Linq.Expressions;
using System.Net;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class PatchFieldTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void NullJsonValueDeserializesForNullablePatchFields()
    {
        var payload = JsonSerializer.Deserialize<NullablePatchPayload>(
            """{"number":null,"tags":null,"part":null,"notes":null}""",
            JsonOptions);

        Assert.NotNull(payload);
        Assert.True(payload.Number.IsSet);
        Assert.Null(payload.Number.Value);
        Assert.True(payload.Tags.IsSet);
        Assert.Null(payload.Tags.Value);
        Assert.True(payload.Part.IsSet);
        Assert.Null(payload.Part.Value);
        Assert.True(payload.Notes.IsSet);
        Assert.Null(payload.Notes.Value);

        var absent = JsonSerializer.Deserialize<NullablePatchPayload>("{}", JsonOptions);
        Assert.Equal(new NullablePatchPayload(default, default, default, default), absent);
    }

    [Fact]
    public void NullJsonValueThrowsJsonExceptionForNonNullableValueType()
    {
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<UpdateWidget>("""{"quantity":null}""", JsonOptions));
    }

    [Fact]
    public Task PatchEndpointReturnsUnprocessableEntityForNullNonNullableValueType() =>
        AssertPatchNullRejectedAsync("""{"quantity":null}""", "quantity");

    [Fact]
    public async Task PatchEndpointReturnsUnprocessableEntityForNullNonNullableReferenceTypeWithoutNotEmpty()
    {
        var validator = new InlineValidator<UpdateWidget>();
        validator.RuleFor(widget => widget.Name.Value).MaximumLength(50).When(widget => widget.Name.IsSet);
        var body = await AssertPatchNullRejectedAsync("""{"name":null}""", "name", services => services.AddRequestValidator(validator));
        Assert.Equal("The name field is required.", ErrorTests.Errors(body)["name"]?[0]?.GetValue<string>());
    }

    private static async Task<System.Text.Json.Nodes.JsonObject> AssertPatchNullRejectedAsync(
        string json,
        string field,
        Action<IServiceCollection>? services = null)
    {
        var app = TestApi.Create(Widgets.Setup(services: services));
        await using var lifetime = app.ConfigureAwait(false);
        using var api = await app.StartClientAsync().ConfigureAwait(false);
        var widget = app.Service<WidgetStore>().Add("Seed", 1);

        using var response = await api.SendJsonAsync(HttpMethod.Patch, $"/v1/test-widgets/{widget.Id}", json).ConfigureAwait(false);
        var body = await TestApi.ReadAsync(response).ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.True(ErrorTests.Errors(body).ContainsKey(field));
        return body;
    }

    [Fact]
    public void FieldNameHandlesUnaryAndNullExpressions()
    {
        Expression<Func<UpdateWidget, object?>> boxed = widget => widget.Quantity;
        var member = typeof(UpdateWidget).GetProperty(nameof(UpdateWidget.Quantity));

        Assert.Equal("quantity", ValidationSetup.FieldName(member, boxed));
        Assert.Null(ValidationSetup.FieldName(null, boxed));
    }

    [Fact]
    public void MaxItemsValidatorAllowsNullCollection()
    {
        var validator = new MaxItemsValidator<NullablePatchPayload, string[]?>(3);
        var context = new ValidationContext<NullablePatchPayload>(new NullablePatchPayload(default, default, default, default));

        Assert.True(validator.IsValid(context, null));
    }

    [Fact]
    public async Task RequestValidationSkipsNullArguments()
    {
        var context = new DefaultHttpContext();
        await RequestValidation.ValidateAsync([(0, typeof(IValidator<UpdateWidget>))], _ => null, context);
    }

    private sealed record NullablePatchPayload(
        PatchField<int?> Number,
        PatchField<string[]?> Tags,
        PatchField<WidgetPart?> Part,
        PatchField<string?> Notes);
}
