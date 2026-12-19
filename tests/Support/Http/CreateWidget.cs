namespace Larasharp.Tests.Support.Http;

/// <summary>The create input, with nested parts, a pattern, a date and a conditional field.</summary>
internal sealed record CreateWidget(
    string? Name,
    int? Quantity,
    IReadOnlyList<string>? Tags,
    IReadOnlyList<WidgetPart>? Parts,
    DateOnly? AvailableOn,
    string? Code,
    string? Notes);
