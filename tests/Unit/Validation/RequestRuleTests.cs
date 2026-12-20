using FluentValidation;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Http;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class RequestRuleTests
{
    [Fact]
    public void RulesWithoutExpressionsUseMemberNamesWhenAvailable()
    {
        var member = typeof(CreateWidget).GetProperty(nameof(CreateWidget.AvailableOn));
        Assert.Equal("available_on", ValidationSetup.FieldName(member, null));
        Assert.Null(ValidationSetup.FieldName(null, null));
    }

    [Fact]
    public void CollectionLimitRequiresARule() =>
        Assert.Throws<ArgumentNullException>("rule", () => CollectionRules.MaxItems<CreateWidget, string[]>(null!, 3));

    [Fact]
    public async Task MissingArgumentSkipsValidatorResolution()
    {
        var context = new DefaultHttpContext();
        await RequestValidation.ValidateAsync([(0, typeof(IValidator<CreateWidget>))], _ => null, context);
    }
}
