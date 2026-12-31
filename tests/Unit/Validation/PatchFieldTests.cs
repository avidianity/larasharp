using FluentValidation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Http;
using System.Linq.Expressions;
using System.Net;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class PatchFieldTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions AnimalJsonOptions = CreateAnimalJsonOptions();
    private static readonly JsonSerializerOptions SentinelJsonOptions = CreateSentinelJsonOptions();

    private static JsonSerializerOptions CreateAnimalJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new BaseAnimalConverter());
        return options;
    }

    private static JsonSerializerOptions CreateSentinelJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new SentinelNumberConverter());
        options.Converters.Add(new SentinelTextConverter());
        return options;
    }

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
        Assert.Equal("The name field is required.", TestApi.Errors(body)["name"]?[0]?.GetValue<string>());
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
        Assert.True(TestApi.Errors(body).ContainsKey(field));
        return body;
    }

    [Fact]
    public void FieldNameHandlesUnaryAndNullExpressions()
    {
        Expression<Func<UpdateWidget, object?>> boxed = widget => widget.Quantity;
        Expression<Func<UpdateWidget, object?>> boxedValue = widget => widget.Quantity.Value;
        var member = typeof(UpdateWidget).GetProperty(nameof(UpdateWidget.Quantity));
        var valueMember = typeof(PatchField<int>).GetProperty(nameof(PatchField<int>.Value));
        Expression<Func<NullablePatchPayload, int>> nullablePatchValue = payload => payload.Number.Value!.Value;
        Expression<Func<NullableHolder, int>> nullableValue = holder => holder.Count!.Value;

        Assert.Equal("quantity", ValidationSetup.FieldName(member, boxed));
        Assert.Equal("quantity", ValidationSetup.FieldName(valueMember, boxedValue));
        Assert.Null(ValidationSetup.FieldName(null, boxed));
        Assert.Equal("number", ValidationSetup.FieldName(null, nullablePatchValue));
        Assert.Equal("count", ValidationSetup.FieldName(null, nullableValue));
        Assert.Equal(1, new NullableHolder(1).Count);
    }

    [Fact]
    public void PatchFieldDeserializesWithBaseTypeConverter()
    {
        var payload = JsonSerializer.Deserialize<AnimalPatch>("""{"pet":"rex"}""", AnimalJsonOptions);

        Assert.NotNull(payload);
        Assert.True(payload.Pet.IsSet);
        Assert.Equal("rex", payload.Pet.Value?.Name);
        Assert.Equal("rex", new AnimalPatch(new PatchField<Dog>(new Dog("rex"))).Pet.Value?.Name);
    }

    [Fact]
    public void NullJsonValueDelegatesToCustomConvertersWithHandleNullTrue()
    {
        var payload = JsonSerializer.Deserialize<SentinelPatch>("""{"number":null,"text":null}""", SentinelJsonOptions);

        Assert.NotNull(payload);
        Assert.True(payload.Number.IsSet);
        Assert.Equal(new SentinelNumber(-1), payload.Number.Value);
        Assert.True(payload.Text.IsSet);
        Assert.Equal("missing", payload.Text.Value?.Value);
        Assert.Equal(1, new SentinelPatch(new PatchField<SentinelNumber>(new SentinelNumber(1)), new PatchField<SentinelText>(new SentinelText("a"))).Number.Value.Value);
    }

    [Fact]
    public void NestedJsonErrorPathPreservesOuterPatchFieldPrefix()
    {
        var objectError = Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<NestedJsonErrorPatch>("""{"shippingAddress":{"city":123}}""", JsonOptions));
        Assert.Equal("$.shippingAddress", objectError.Path);

        var arrayError = Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<NestedJsonErrorPatch>("""{"quantities":[1,"bad"]}""", JsonOptions));
        Assert.Equal("$.quantities", arrayError.Path);

        var baseConverterError = Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<AnimalPatch>("""{"pet":123}""", AnimalJsonOptions));
        Assert.Equal("$.pet", baseConverterError.Path);

        var sample = new NestedJsonErrorPatch(new PatchField<AddressValue>(new AddressValue("Austin")), new PatchField<int[]>([1]));
        Assert.Equal("Austin", sample.ShippingAddress.Value?.City);
        Assert.Equal([1], sample.Quantities.Value!);
    }

    [Fact]
    public void MaxItemsValidatorAllowsNullCollection()
    {
        var validator = new MaxItemsValidator<NullablePatchPayload, string[]?>(3);
        var context = new ValidationContext<NullablePatchPayload>(new NullablePatchPayload(default, default, default, default));

        Assert.True(validator.IsValid(context, null));
    }

    [Fact]
    public void MaxItemsValidatorRejectsNegativeAndHandlesIntMaxValue()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaxItemsValidator<NullablePatchPayload, string[]?>(-1));
        var validator = new MaxItemsValidator<NullablePatchPayload, string[]?>(int.MaxValue);
        var context = new ValidationContext<NullablePatchPayload>(new NullablePatchPayload(default, default, default, default));
        Assert.True(validator.IsValid(context, ["a"]));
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
        Assert.Equal("The city field is required.", TestApi.Errors(body)[field]?[0]?.GetValue<string>());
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
        var app = TestApi.Create(NestedPatchController.Setup());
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
        var errors = TestApi.Errors(body);
        Assert.True(errors.ContainsKey("addresses.home.city"), body.ToJsonString());
        Assert.False(errors.ContainsKey("addresses.0.value.city"), body.ToJsonString());
    }

    [Fact]
    public async Task PatchFieldCollectionElementsUnwrapAndRejectNullElements()
    {
        var (nestedStatus, nestedBody) = await SendNestedPatchAsync("/v1/nested-patch-list-orders", """{"lines":[{"city":null}]}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nestedStatus);
        var nestedErrors = TestApi.Errors(nestedBody);
        Assert.True(nestedErrors.ContainsKey("lines.0.city"), nestedBody.ToJsonString());
        Assert.False(nestedErrors.ContainsKey("lines.0.value.city"), nestedBody.ToJsonString());

        var (nullLineStatus, nullLineBody) = await SendNestedPatchAsync("/v1/nested-patch-list-orders", """{"lines":[null]}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nullLineStatus);
        Assert.True(TestApi.Errors(nullLineBody).ContainsKey("lines.0"), nullLineBody.ToJsonString());

        var (nullTagStatus, nullTagBody) = await SendNestedPatchAsync("/v1/nested-patch-list-orders", """{"tags":["ok",null]}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nullTagStatus);
        Assert.True(TestApi.Errors(nullTagBody).ContainsKey("tags.1"), nullTagBody.ToJsonString());
    }

    [Fact]
    public void AotPatchFieldConverterHandlesValueTypesNullableAndCustomConverters()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new AotPatchFieldTestFactory());
        options.Converters.Add(new SentinelNumberConverter());
        options.Converters.Add(new SentinelTextConverter());

        var payload = JsonSerializer.Deserialize<NullablePatchPayload>(
            """{"number":42,"tags":["a"],"part":null,"notes":null}""",
            options);
        Assert.NotNull(payload);
        Assert.True(payload.Number.IsSet);
        Assert.Equal(42, payload.Number.Value);
        Assert.True(payload.Tags.IsSet);
        Assert.Equal(["a"], payload.Tags.Value!);
        Assert.True(payload.Part.IsSet);
        Assert.Null(payload.Part.Value);
        Assert.True(payload.Notes.IsSet);
        Assert.Null(payload.Notes.Value);

        var serialized = JsonSerializer.Serialize(payload, options);
        Assert.Contains("\"number\":42", serialized, StringComparison.Ordinal);

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<UpdateWidget>("""{"quantity":null}""", options));

        var sentinel = JsonSerializer.Deserialize<SentinelPatch>("""{"number":null,"text":null}""", options);
        Assert.NotNull(sentinel);
        Assert.Equal(new SentinelNumber(-1), sentinel.Number.Value);
        Assert.Equal("missing", sentinel.Text.Value?.Value);
    }

    [Fact]
    public void ChildValidatorResolverUsesPublicGetValidatorAndHandlesProviderAdaptors()
    {
        var child = new InlineValidator<string>();
        var directAdaptor = new FluentValidation.Validators.ChildValidatorAdaptor<NullablePatchPayload, string>(child, typeof(InlineValidator<string>));
        Assert.Same(child, ChildValidatorResolver.TryGet(directAdaptor));

        var throwingProviderAdaptor = new FluentValidation.Validators.ChildValidatorAdaptor<NullablePatchPayload, string>(
            (ValidationContext<NullablePatchPayload> context, string value) =>
            {
                ArgumentNullException.ThrowIfNull(context.InstanceToValidate);
                return child;
            },
            typeof(InlineValidator<string>));
        Assert.Null(ChildValidatorResolver.TryGet(throwingProviderAdaptor));
    }

    [Fact]
    public void CatalogScopeDoubleDisposeDoesNotClobberLaterScope()
    {
        var catalogA = MessageCatalog.Load(AppContext.BaseDirectory);
        var catalogB = MessageCatalog.Load(AppContext.BaseDirectory);
        ValidationSetup.Apply(catalogA);

        var first = ValidationSetup.UseCatalog(catalogA);
        first.Dispose();

        using var second = ValidationSetup.UseCatalog(catalogB);
        first.Dispose();
        Assert.NotEmpty(ValidatorOptions.Global.LanguageManager.GetString("NotNullValidator"));
    }

    private sealed class AotPatchFieldTestFactory : System.Text.Json.Serialization.JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => PatchFieldType.IsPatchField(typeToConvert);

        public override System.Text.Json.Serialization.JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            PatchFieldConverterFactory.CreateAotConverter(typeToConvert, typeToConvert.GetGenericArguments()[0]);
    }

    [Fact]
    public async Task SecondCollectionElementAndExactMaxItemsBoundaryWork()
    {
        var (status, body) = await SendNestedPatchAsync("/v1/nested-orders", """{"lines":[{"city":"Austin"},{"city":null}]}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.True(TestApi.Errors(body).ContainsKey("lines.1.city"), body.ToJsonString());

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

    private sealed record NullableHolder(int? Count);

    private sealed record AddressValue(string City);

    private sealed record NestedJsonErrorPatch(PatchField<AddressValue> ShippingAddress, PatchField<int[]> Quantities);

    private abstract record Animal(string Name);

    private sealed record Dog(string Name) : Animal(Name);

    private sealed record AnimalPatch(PatchField<Dog> Pet);

    private sealed class BaseAnimalConverter : System.Text.Json.Serialization.JsonConverter<Animal>
    {
        public override bool CanConvert(Type typeToConvert) => typeof(Animal).IsAssignableFrom(typeToConvert);

        public override Animal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String
                ? new Dog(reader.GetString() ?? "")
                : throw new JsonException("The JSON value could not be converted to Animal.");

        public override void Write(Utf8JsonWriter writer, Animal value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Name);
    }

    private readonly record struct SentinelNumber(int Value);

    private sealed record SentinelText(string Value);

    private sealed record SentinelPatch(PatchField<SentinelNumber> Number, PatchField<SentinelText> Text);

    private sealed class SentinelNumberConverter : System.Text.Json.Serialization.JsonConverter<SentinelNumber>
    {
        public override bool HandleNull => true;

        public override SentinelNumber Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Null ? new SentinelNumber(-1) : new SentinelNumber(reader.GetInt32());

        public override void Write(Utf8JsonWriter writer, SentinelNumber value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value.Value);
    }

    private sealed class SentinelTextConverter : System.Text.Json.Serialization.JsonConverter<SentinelText>
    {
        public override bool HandleNull => true;

        public override SentinelText Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Null ? new SentinelText("missing") : new SentinelText(reader.GetString() ?? "");

        public override void Write(Utf8JsonWriter writer, SentinelText value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Value);
    }
}
