using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.OpenApi;
using Larasharp.Tests.Support.Http;
using Xunit;

namespace Larasharp.Tests.Feature.OpenApi;

public sealed class DocumentSettingsTests
{
    [Fact]
    public async Task DocumentIdentityAndFilteringDoNotChangeControllerUrls()
    {
        var settings = new OpenApiSettings("partners", "2027-04")
        {
            Title = "External API",
            Configure = options => options.ShouldInclude = description => description.RelativePath == "probe/pages",
        };
        await using var app = Application.Configure().CreateWeb([], new ApplicationBuilderOptions
        {
            OpenApi = settings,
            Services = services =>
            {
                TestRoutes.Controllers(typeof(ProbeController))(services);
                services.AddSingleton<FluentValidation.IValidator<ProbeInput>>(new FluentValidation.InlineValidator<ProbeInput>());
            },
        });
        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation);
        Assert.Equal("External API", contract["info"]!["title"]!.GetValue<string>());
        Assert.Equal("2027-04", contract["info"]!["version"]!.GetValue<string>());
        Assert.Equal("/probe/pages", Assert.Single(contract["paths"]!.AsObject()).Key);
    }
}
