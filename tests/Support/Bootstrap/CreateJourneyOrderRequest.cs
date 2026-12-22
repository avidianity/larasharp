namespace Larasharp.Tests.Support.Bootstrap;

internal sealed record CreateJourneyOrderRequest(string Reference, int Quantity, string CustomerEmail);
