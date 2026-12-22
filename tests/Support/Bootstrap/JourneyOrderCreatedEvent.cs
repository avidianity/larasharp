namespace Larasharp.Tests.Support.Bootstrap;

internal sealed record JourneyOrderCreatedEvent(string Reference, string Actor, string SignedUrl);
