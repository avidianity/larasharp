using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Routing;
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

    [Theory]
    [InlineData("/v1/nested-orders", """{"address":{"city":null}}""", "address.city")]
    [InlineData("/v1/nested-patch-orders", """{"address":{"city":null}}""", "address.city")]
    [InlineData("/v1/nested-orders", """{"lines":[{"city":null}]}""", "lines.0.city")]
    public async Task NestedNullNonNullablePatchFieldReturnsUnprocessableEntity(string path, string json, string field)
    {
        var (status, body) = await SendNestedPatchAsync(path, json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("The city field is required.", ErrorTests.Errors(body)[field]?[0]?.GetValue<string>());
    }

    [Fact]
    public async Task NestedNullablePatchFieldAllowsNull()
    {
        var (status, _) = await SendNestedPatchAsync("/v1/nested-orders", """{"address":{"notes":null}}""");
        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task CyclicObjectGraphTerminatesSafelyDuringPatchValidation()
    {
        var services = new ServiceCollection();
        services.AddSingleton(MessageCatalog.Load(AppContext.BaseDirectory));
        services.AddRequestValidator(new InlineValidator<CyclicPatch>());
        await using var provider = services.BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = provider };

        var valid = new CyclicPatch { Name = new PatchField<string>("ok") };
        valid.Next = valid;
        await RequestValidation.ValidateAsync([(0, typeof(IValidator<CyclicPatch>))], _ => valid, context);

        var invalid = new CyclicPatch { Name = new PatchField<string>(null) };
        invalid.Next = invalid;
        var error = await Assert.ThrowsAsync<HttpException>(() =>
            RequestValidation.ValidateAsync([(0, typeof(IValidator<CyclicPatch>))], _ => invalid, context));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, error.Status);
        Assert.True(error.Errors.ContainsKey("name"));
    }

    private static async Task<(HttpStatusCode Status, System.Text.Json.Nodes.JsonObject Body)> SendNestedPatchAsync(
        string path,
        string json)
    {
        var setup = new ApplicationBuilderOptions
        {
            Services = services =>
            {
                TestRoutes.Controllers(typeof(NestedPatchController))(services);
                services.AddTransient(_ => new NestedPatchController());
                services.AddRequestValidator(new InlineValidator<NestedPatchController.UpdateOrderPatch>());
                services.AddRequestValidator(new InlineValidator<NestedPatchController.WrappedOrderPatch>());
                services.AddRequestValidator(new InlineValidator<NestedPatchController.MapOrderPatch>());
                services.AddRequestValidator(new InlineValidator<NestedPatchController.PatchListOrderPatch>());
            },
        };
        var app = TestApi.Create(setup);
        await using var lifetime = app.ConfigureAwait(false);
        using var api = await app.StartClientAsync().ConfigureAwait(false);
        using var response = await api.SendJsonAsync(HttpMethod.Patch, path, json).ConfigureAwait(false);
        var body = await TestApi.ReadAsync(response).ConfigureAwait(false);
        return (response.StatusCode, body);
    }

    [Fact]
    public void NestedPatchRecordsHoldValues()
    {
        var address = new NestedPatchController.AddressPatch(new PatchField<string>("Austin"), new PatchField<string?>(null));
        Assert.Equal("Austin", new NestedPatchController.UpdateOrderPatch(address, [address]).Address?.City.Value);
        Assert.Equal("Austin", new NestedPatchController.WrappedOrderPatch(new PatchField<NestedPatchController.AddressPatch>(address)).Address.Value?.City.Value);
        Assert.Equal("Austin", new NestedPatchController.MapOrderPatch(new Dictionary<string, NestedPatchController.AddressPatch> { ["home"] = address }).Addresses?["home"].City.Value);
        Assert.Equal("Austin", new NestedPatchController.PatchListOrderPatch([new PatchField<NestedPatchController.AddressPatch>(address)], [new PatchField<string>("a")]).Lines?[0].Value?.City.Value);
    }

    [Fact]
    public async Task DictionaryNestedNonNullablePatchFieldReportsKeyPath()
    {
        var (status, body) = await SendNestedPatchAsync("/v1/nested-map-orders", """{"addresses":{"home":{"city":null}}}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        var errors = ErrorTests.Errors(body);
        Assert.True(errors.ContainsKey("addresses.home.city"), body.ToJsonString());
        Assert.False(errors.ContainsKey("addresses.0.value.city"), body.ToJsonString());
    }

    [Fact]
    public async Task PatchFieldCollectionElementsUnwrapAndRejectNullElements()
    {
        var (nestedStatus, nestedBody) = await SendNestedPatchAsync("/v1/nested-patch-list-orders", """{"lines":[{"city":null}]}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nestedStatus);
        var nestedErrors = ErrorTests.Errors(nestedBody);
        Assert.True(nestedErrors.ContainsKey("lines.0.city"), nestedBody.ToJsonString());
        Assert.False(nestedErrors.ContainsKey("lines.0.value.city"), nestedBody.ToJsonString());

        var (nullLineStatus, nullLineBody) = await SendNestedPatchAsync("/v1/nested-patch-list-orders", """{"lines":[null]}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nullLineStatus);
        Assert.True(ErrorTests.Errors(nullLineBody).ContainsKey("lines.0"), nullLineBody.ToJsonString());

        var (nullTagStatus, nullTagBody) = await SendNestedPatchAsync("/v1/nested-patch-list-orders", """{"tags":["ok",null]}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nullTagStatus);
        Assert.True(ErrorTests.Errors(nullTagBody).ContainsKey("tags.1"), nullTagBody.ToJsonString());
    }

    [Fact]
    public async Task SecondCollectionElementAndExactMaxItemsBoundaryWork()
    {
        var (status, body) = await SendNestedPatchAsync("/v1/nested-orders", """{"lines":[{"city":"Austin"},{"city":null}]}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.True(ErrorTests.Errors(body).ContainsKey("lines.1.city"), body.ToJsonString());

        var validator = new MaxItemsValidator<NullablePatchPayload, string[]?>(2);
        var context = new ValidationContext<NullablePatchPayload>(new NullablePatchPayload(default, default, default, default));
        Assert.True(validator.IsValid(context, ["a", "b"]));
        Assert.False(validator.IsValid(context, ["a", "b", "c"]));

        var arrayPayload = new ArrayAndIndexerPatch { Items = [new PatchField<string>(null)] };
        var httpContext = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection()
                .AddSingleton<IValidator<ArrayAndIndexerPatch>>(new InlineValidator<ArrayAndIndexerPatch>())
                .AddSingleton(Larasharp.Framework.Http.MessageCatalog.Load(AppContext.BaseDirectory))
                .BuildServiceProvider(),
        };
        var error = await Assert.ThrowsAsync<Larasharp.Framework.Http.Exceptions.HttpException>(() =>
            RequestValidation.ValidateAsync([(0, typeof(IValidator<ArrayAndIndexerPatch>))], _ => arrayPayload, httpContext));
        Assert.True(error.Errors.ContainsKey("items.0"));
    }

    private sealed class ArrayAndIndexerPatch
    {
        private string? written;
        public PatchField<string>[] Items { get; init; } = [];
        public string WriteOnly { set => written = value; }
        public string this[int index] => written ?? index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class CyclicPatch
    {
        public CyclicPatch? Next { get; set; }

        public PatchField<string> Name { get; set; }
    }

    private sealed record NullablePatchPayload(
        PatchField<int?> Number,
        PatchField<string[]?> Tags,
        PatchField<WidgetPart?> Part,
        PatchField<string?> Notes);
}
