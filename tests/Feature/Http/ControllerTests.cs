using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Http;
using System.Net;
using FluentValidation;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class ControllerTests
{
    [Fact]
    public void ActionsCanBeCalledWithoutHosting()
    {
        var result = new ProbeController().Echo(new ProbeInput(1), new ProbeInput(2));
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(result);
    }

    [Fact]
    public async Task AttributeRoutesBindAndSerializeWithoutAnImplicitPrefix()
    {
        var app = Create();
        await using (app.ConfigureAwait(false))
        {
            using var api = await app.StartClientAsync();
            using var response = await api.SendJsonAsync(HttpMethod.Post, "/probe/7", """{"item_id":9}""");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await TestApi.ReadAsync(response);
            Assert.Equal(7, body["route_id"]?.GetValue<int>());
            Assert.Equal(9, body["body_id"]?.GetValue<int>());
        }
    }

    [Theory]
    [InlineData("0", """{"item_id":1}""", "item_id", "Must be positive.")]
    [InlineData("1", """{"item_id":0}""", "item_id", "Must be positive.")]
    [InlineData("bad", """{"item_id":1}""", "item_id", "The item_id field has an invalid type.")]
    [InlineData("1", """{"item_id":"1"}""", "item_id", "The item_id field has an invalid type.")]
    [InlineData("1", """{"unknown":1}""", "unknown", "The unknown field is not allowed.")]
    [InlineData("1", "{", "body", "The request body must be valid JSON.")]
    [InlineData("1", "null", "body", "The request body must be valid JSON.")]
    [InlineData("1", "", "body", "The request body must be valid JSON.")]
    public async Task InvalidInputsUseFrameworkErrors(string id, string json, string field, string message)
    {
        var app = Create();
        await using (app.ConfigureAwait(false))
        {
            using var api = await app.StartClientAsync();
            using var response = await api.SendJsonAsync(HttpMethod.Post, "/probe/" + id, json);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var body = await TestApi.ReadAsync(response);
            Assert.Equal("validation_failed", body["code"]?.GetValue<string>());
            Assert.Equal(message, ErrorTests.Errors(body)[field]?[0]?.GetValue<string>());
        }
    }

    [Fact]
    public async Task MissingValidatorsStopStartup()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            var app = Create(register: false);
            await using (app.ConfigureAwait(false))
                await app.StartAsync(TestApi.Cancellation).ConfigureAwait(false);
        });
        Assert.Contains("ProbeInput without a registered validator", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ControllerPoliciesApplyToRequestsAndReplay()
    {
        await using var app = Create();
        using var client = await app.StartClientAsync();
        const string Path = "/probe/retry";
        using var missing = await client.SendJsonAsync(HttpMethod.Post, Path, "{}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        using var first = await client.SendJsonAsync(HttpMethod.Post, Path, "{}", "same");
        using var again = await client.SendJsonAsync(HttpMethod.Post, Path, "{}", "same");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("30", first.Headers.GetValues("X-RateLimit-Limit").Single());
        Assert.Equal("true", again.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal((await TestApi.ReadAsync(first))["trace"]?.ToString(), (await TestApi.ReadAsync(again))["trace"]?.ToString());
    }

    [Fact]
    public async Task PaginationBindsAndDocumentsQueryParameters()
    {
        await using var app = Create();
        using var client = await app.StartClientAsync();
        using var page = await client.GetPathAsync("/probe/pages?per_page=6");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(6, (await TestApi.ReadAsync(page))["per_page"]?.GetValue<int>());
        using var invalid = await client.GetPathAsync("/probe/pages?per_page=101");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation);
        var operation = contract["paths"]!["/probe/pages"]!["get"];
        Assert.Null(operation!["requestBody"]);
        var parameters = ContractSchema.Parameters(operation);
        Assert.Equal(["query cursor", "query per_page"], parameters.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(100, parameters["query per_page"]["schema"]!["maximum"]!.GetValue<int>());
    }

    [Fact]
    public async Task EmptyControllerErrorsUseTheFrameworkEnvelope()
    {
        await using var app = Create();
        using var client = await app.StartClientAsync();
        using var response = await client.GetPathAsync("/probe/missing");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await TestApi.ReadAsync(response);
        Assert.Equal("not_found", body["code"]?.GetValue<string>());
        Assert.Equal(response.Headers.GetValues("X-Request-Id").Single(), body["request_id"]?.GetValue<string>());
    }

    [Fact]
    public async Task ValidatorsResolveDependenciesInTheRequestScope()
    {
        var requests = new List<ScopeProbe>();
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            OpenApi = TestRoutes.Settings,
            Services = services =>
            {
                TestRoutes.Controllers(typeof(ProbeController))(services);
                services.AddSingleton(System.Threading.Channels.Channel.CreateUnbounded<ScopeProbe>());
                services.AddScoped<ScopeProbe>();
                services.AddScoped<IValidator<ProbeInput>>(provider =>
                {
                    var scope = provider.GetRequiredService<ScopeProbe>();
                    var validator = new InlineValidator<ProbeInput>();
                    validator.RuleFor(input => input.ItemId).Custom((_, _) => requests.Add(scope));
                    return validator;
                });
            },
        }, "Development");
        using var api = await app.StartClientAsync();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await api.SendJsonAsync(HttpMethod.Post, "/probe/1", """{"item_id":2}""");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Equal(4, requests.Count);
        Assert.Same(requests[0], requests[1]);
        Assert.NotSame(requests[0], requests[2]);
        Assert.Same(requests[2], requests[3]);
    }

    private static WebApplication Create(bool register = true) => TestApi.Create(new ApplicationBuilderOptions
    {
        OpenApi = TestRoutes.Settings,
        Services = services =>
        {
            TestRoutes.Controllers(typeof(ProbeController))(services);
            if (register)
            {
                var validator = new InlineValidator<ProbeInput>();
                validator.RuleFor(input => input.ItemId).GreaterThan(0).WithMessage("Must be positive.");
                services.AddRequestValidator(validator);
            }
        },
    });
}
