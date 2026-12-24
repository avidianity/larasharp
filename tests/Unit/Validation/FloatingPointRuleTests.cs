using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Unit.Validation;

public sealed class FloatingPointRuleTests
{
    public static TheoryData<object, string, bool> Cases() => new()
    {
        { 0.1d, "max:0.1", true },
        { 0.1f, "max:0.1", true },
        { 0.10001d, "max:0.1", false },
        { 19.99d, "min:19.99", true },
        { 19.98d, "min:19.99", false },
        { 19.99d, "between:19.99,20", true },
        { 19.99d, "multiple_of:0.01", true },
        { 19.99f, "multiple_of:0.01", true },
        { 19.995d, "multiple_of:0.01", false },
        { 19.99d, "decimal:2", true },
        { 19.999d, "decimal:2", false },
        { 1152921504606846976d, "max:1152921504606846976", true },
        { 1152921504606846976d, "max:1152921504606846975", false },
        { 1e-300d, "min:0", true },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ARuleComparesTheDecimalThatTheFloatingPointValueShows(object value, string rule, bool passes)
    {
        var result = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["n"] = value },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["n"] = "numeric|" + rule }).CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(passes, !result.Fails);
    }
}
