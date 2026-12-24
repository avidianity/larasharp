using Larasharp.Framework.Validation;

namespace Larasharp.Tests.McpHost;

internal sealed class SummarizeInputValidator : Validator<SummarizeInput>
{
    protected override void Rules(RuleBuilder<SummarizeInput> rules)
    {
        rules.Field(input => input.OrderNumber, "required|max:10");
        rules.Field(input => input.Words, "nullable|integer|between:10,500");
    }
}
