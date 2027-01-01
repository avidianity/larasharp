using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed record TiaTestSelection(
    IXunitTestCase TestCase,
    TiaTestDecision Decision,
    TiaSelectionReason Reason,
    string Detail);
