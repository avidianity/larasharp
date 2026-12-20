using Larasharp.Framework.Validation;
using Larasharp.Tests.Feature.Http;
using Larasharp.Tests.Support.Http;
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
    public async Task PatchEndpointReturnsUnprocessableEntityForNullNonNullableValueType()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        var widget = app.Service<WidgetStore>().Add("Seed", 1);

        using var response = await api.SendJsonAsync(
            HttpMethod.Patch,
            $"/v1/test-widgets/{widget.Id}",
            """{"quantity":null}""");
        var body = await TestApi.ReadAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.True(ErrorTests.Errors(body).ContainsKey("quantity"));
    }

    private sealed record NullablePatchPayload(
        PatchField<int?> Number,
        PatchField<string[]?> Tags,
        PatchField<WidgetPart?> Part,
        PatchField<string?> Notes);
}
