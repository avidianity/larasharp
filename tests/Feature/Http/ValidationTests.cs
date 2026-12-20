using FluentValidation;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Http;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class ValidationTests
{
    private const string Valid = """{"name":"Bolt","quantity":5,"tags":["steel"],"parts":[{"sku":"P-1","count":2}],"available_on":"2026-02-28","code":"ABC"}""";

    [Fact]
    public async Task AValidBodyReachesTheHandler()
    {
        var (status, body, handled) = await PostAsync(Valid);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("Bolt", body["name"]?.GetValue<string>());
        Assert.Equal(1, handled);
    }

    [Theory]
    [InlineData("""{"quantity":5}""", "name", "The name field is required.")]
    [InlineData("""{"name":"","quantity":5}""", "name", "The name field is required.")]
    [InlineData("""{"name":"Bolt"}""", "quantity", "The quantity field is required.")]
    [InlineData("""{"name":"Bolt","quantity":0}""", "quantity", "The quantity field must be between 1 and 1000.")]
    [InlineData("""{"name":"Bolt","quantity":5,"code":"abc"}""", "code", "The code field format is invalid.")]
    [InlineData("""{"name":"Bolt","quantity":5,"tags":["a","b","c","d","e","f"]}""", "tags", "The tags field must not have more than 5 items.")]
    [InlineData("""{"name":"Bolt","quantity":5,"tags":["ok",""]}""", "tags.1", "The tags field is required.")]
    [InlineData("""{"name":"Bolt","quantity":5,"parts":[{"sku":"A","count":1},{"count":1}]}""", "parts.1.sku", "The sku field is required.")]
    [InlineData("""{"name":"Bolt","quantity":5,"parts":[null]}""", "parts.0", "The parts field is required.")]
    [InlineData("""{"name":"Bolt","quantity":500}""", "notes", "The notes field is required.")]
    [InlineData("""{"name":"Bolt","quantity":"5"}""", "quantity", "The quantity field has an invalid type.")]
    [InlineData("""{"name":"Bolt","quantity":5,"parts":[{"sku":"A","count":"x"}]}""", "parts.0.count", "The parts.0.count field has an invalid type.")]
    [InlineData("""{"name":"Bolt","quantity":5,"available_on":"2026-02-30"}""", "available_on", "The available_on field has an invalid type.")]
    [InlineData("""{"name":"Bolt","quantity":5,"color":"red"}""", "color", "The color field is not allowed.")]
    [InlineData("""{"name":"Bolt","quantity":5,"parts":[{"sku":"A","count":1,"size":3}]}""", "parts.0.size", "The parts.0.size field is not allowed.")]
    [InlineData("""{"name":"Bolt",""", "body", "The request body must be valid JSON.")]
    public async Task InvalidInputIsRejectedBeforeTheHandler(string json, string field, string message)
    {
        var (status, body, handled) = await PostAsync(json);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("validation_failed", body["code"]?.GetValue<string>());
        Assert.True(ErrorTests.Errors(body).ContainsKey(field), body.ToJsonString());
        Assert.Equal(message, ErrorTests.Errors(body)[field]?[0]?.GetValue<string>());
        Assert.Equal(0, handled);
    }

    [Fact]
    public async Task EveryFailureIsReportedAtOnce()
    {
        var (_, body, _) = await PostAsync("""{"name":"","quantity":0,"code":"x"}""");
        Assert.Equal(["code", "name", "quantity"], ErrorTests.Errors(body).Select(error => error.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ValidatorsAcceptValidRecordsWithoutTheHost()
    {
        var widget = new CreateWidget("Bolt", 5, ["steel"], [new WidgetPart("P-1", 2)], new DateOnly(2026, 2, 28), "ABC", null);
        Assert.True(new CreateWidgetValidator().Validate(widget).IsValid);
        Assert.True(new UpdateWidgetValidator().Validate(new UpdateWidget(default, default, default)).IsValid);
        Assert.False(new ChargeValidator().Validate(new Charge(null)).IsValid);
    }

    internal static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private static async Task<(HttpStatusCode Status, JsonObject Body, int Handled)> PostAsync(string json)
    {
        var app = TestApi.Create();
        await using (app.ConfigureAwait(false))
        {
            using var api = await app.StartClientAsync().ConfigureAwait(false);
            using var response = await api.SendJsonAsync(HttpMethod.Post, "/v1/test-widgets", json).ConfigureAwait(false);
            var body = await TestApi.ReadAsync(response).ConfigureAwait(false);
            return (response.StatusCode, body, app.Service<WidgetStore>().Handled);
        }
    }

    [Fact]
    public async Task ValidatorDiscoverySharesEachInstanceWithinItsScopeAndRejectsDuplicates()
    {
        var services = new ServiceCollection();
        var module = new ValidationServiceProvider(typeof(ChargeValidator).Assembly);
        module.Register(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var validator = scope.ServiceProvider.GetRequiredService<ChargeValidator>();
        Assert.Same(validator, scope.ServiceProvider.GetRequiredService<IValidator<Charge>>());
        Assert.Contains(validator, scope.ServiceProvider.GetServices<IValidator>());
        Assert.Throws<InvalidOperationException>(() => module.Register(services));
    }
}
