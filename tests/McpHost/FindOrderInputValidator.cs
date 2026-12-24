using Larasharp.Framework.Validation;

namespace Larasharp.Tests.McpHost;

internal sealed class FindOrderInputValidator : Validator<FindOrderInput>
{
    protected override void Rules(RuleBuilder<FindOrderInput> rules)
    {
        rules.Field(input => input.OrderNumber, "required|max:10");
        rules.Field(input => input.MaxLines, "nullable|integer|between:1,50");
    }
}
