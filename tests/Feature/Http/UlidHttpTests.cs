using FluentValidation;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Http;
using System.Globalization;
using System.Net;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class UlidHttpTests
{
    [Fact]
    public async Task RouteAndQueryBindingAcceptBothCasesAndEmitLowercase()
    {
        await using var app = Create();
        using var client = await app.StartClientAsync();

        var routeId = Ulid.New();
        var queryId = Ulid.New();
        var upperRoute = routeId.ToString("U", CultureInfo.InvariantCulture);
        var upperQuery = queryId.ToString("U", CultureInfo.InvariantCulture);

        using var response = await client.GetAsync(new Uri($"/ulids/{upperRoute}?after={upperQuery}", UriKind.Relative), TestApi.Cancellation).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await TestApi.ReadAsync(response);
        Assert.Equal(routeId.ToString(), body["id"]?.GetValue<string>());
        Assert.Equal(queryId.ToString(), body["after"]?.GetValue<string>());

        var typed = UlidId<UlidBindingController.OrderTag>.New();
        using var typedResponse = await client.GetAsync(new Uri($"/ulids/typed/{typed.Value.ToString("U", CultureInfo.InvariantCulture)}", UriKind.Relative), TestApi.Cancellation).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.OK, typedResponse.StatusCode);
        var typedBody = await TestApi.ReadAsync(typedResponse);
        Assert.Equal(typed.ToString(), typedBody["id"]?.GetValue<string>());

        using var maxResponse = await client.GetAsync(new Uri("/ulids/typed/7ZZZZZZZZZZZZZZZZZZZZZZZZZ", UriKind.Relative), TestApi.Cancellation).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.OK, maxResponse.StatusCode);
        var maxBody = await TestApi.ReadAsync(maxResponse);
        Assert.Equal("7zzzzzzzzzzzzzzzzzzzzzzzzz", maxBody["id"]?.GetValue<string>());
    }

    [Fact]
    public async Task InvalidUlidGivesSameErrorResponseAsInvalidGuid()
    {
        await using var app = Create();
        using var client = await app.StartClientAsync();

        using var badUlidRoute = await client.GetAsync(new Uri("/ulids/not-a-ulid", UriKind.Relative), TestApi.Cancellation).ConfigureAwait(true);
        using var badGuidRoute = await client.GetAsync(new Uri("/guids/not-a-guid", UriKind.Relative), TestApi.Cancellation).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badUlidRoute.StatusCode);
        Assert.Equal(badGuidRoute.StatusCode, badUlidRoute.StatusCode);

        var ulidBody = await TestApi.ReadAsync(badUlidRoute);
        var guidBody = await TestApi.ReadAsync(badGuidRoute);
        Assert.Equal(guidBody["code"]?.GetValue<string>(), ulidBody["code"]?.GetValue<string>());
        Assert.Equal(
            ErrorTests.Errors(guidBody)["id"]?[0]?.GetValue<string>(),
            ErrorTests.Errors(ulidBody)["id"]?[0]?.GetValue<string>());

        var validId = Ulid.New();
        using var badUlidQuery = await client.GetAsync(new Uri($"/ulids/{validId}?after=bad", UriKind.Relative), TestApi.Cancellation).ConfigureAwait(true);
        using var badGuidQuery = await client.GetAsync(new Uri($"/guids/{Guid.NewGuid()}?after=bad", UriKind.Relative), TestApi.Cancellation).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badUlidQuery.StatusCode);
        Assert.Equal(badGuidQuery.StatusCode, badUlidQuery.StatusCode);

        var ulidQueryBody = await TestApi.ReadAsync(badUlidQuery);
        var guidQueryBody = await TestApi.ReadAsync(badGuidQuery);
        Assert.Equal(
            ErrorTests.Errors(guidQueryBody)["after"]?[0]?.GetValue<string>(),
            ErrorTests.Errors(ulidQueryBody)["after"]?[0]?.GetValue<string>());
    }

    [Theory]
    [InlineData("id", "\"bad\"")]
    [InlineData("id", "7")]
    [InlineData("typed", "\"bad\"")]
    [InlineData("entity", "\"bad\"")]
    [InlineData("legacy", "\"7\"")]
    public async Task AnInvalidIdInABodyIsReportedWithItsField(string field, string value)
    {
        await using var app = Create();
        using var client = await app.StartClientAsync();
        using var content = new StringContent($$"""{"{{field}}":{{value}}}""", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri("/ulids", UriKind.Relative), content, TestApi.Cancellation).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var errors = ErrorTests.Errors(await TestApi.ReadAsync(response));
        Assert.Equal($"The {field} field has an invalid type.", errors[field]?[0]?.GetValue<string>());
    }

    private static WebApplication Create() => TestApi.Create(new ApplicationBuilderOptions
    {
        Services = static services =>
        {
            TestRoutes.Controllers(typeof(UlidBindingController))(services);
            services.AddTransient(_ => new UlidBindingController());
            services.AddSingleton<IValidator<UlidBindingController.UlidBody>>(new InlineValidator<UlidBindingController.UlidBody>());
        },
    });
}
