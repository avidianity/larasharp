using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Tests.Support.Http;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class FailureMappingTests
{
    [Theory]
    [InlineData(413, "payload_too_large")]
    [InlineData(418, "bad_request")]
    [InlineData(504, "gateway_timeout")]
    [InlineData(507, "server_error")]
    public async Task ServerRejectionsKeepStatusAndCause(int status, string code)
    {
        await using var app = TestApi.Create();
        var cause = new BadHttpRequestException("Rejected", status);
        var error = ErrorTranslation.Translate(cause, app.Service<MessageCatalog>());
        Assert.Equal(status, error.Status);
        Assert.Equal(code, error.Code);
        Assert.Same(cause, error.InnerException);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("$.items[2]")]
    public async Task MalformedJsonUsesBodyErrorEvenInsideAnArray(string? path)
    {
        await using var app = TestApi.Create();
        var messages = app.Service<MessageCatalog>();
        var cause = new JsonException("Incomplete document", path, 0, 1);
        var error = ErrorTranslation.Translate(new BadHttpRequestException("Invalid request", cause), messages);
        Assert.Equal(422, error.Status);
        Assert.Equal(messages.Get(ErrorTranslation.InvalidJsonKey), Assert.Single(error.Errors["body"]));
    }

    [Fact]
    public async Task MissingTranslationsIdentifyEveryMissingKey()
    {
        await using var app = TestApi.Create();
        var messages = app.Service<MessageCatalog>();
        const string Missing = "example.missing";
        Assert.Throws<KeyNotFoundException>(() => messages.Get(Missing));
        var error = Assert.Throws<KeyNotFoundException>(() =>
            messages.Require([Missing, ErrorTranslation.InvalidJsonKey, "example.other"]));
        Assert.EndsWith("example.missing, example.other", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConflictAllowsDomainSpecificMessages()
    {
        var error = HttpException.Conflict("sold_out", "inventory.unavailable");
        Assert.Equal("inventory.unavailable", error.MessageKey);
        Assert.Equal("sold_out", error.Code);
    }

    [Fact]
    public void OutageWithoutAnEstimateOmitsRetryAfter() =>
        Assert.Empty(HttpException.ServiceUnavailable().Headers);
}
