using Larasharp.Framework.Events;

namespace Larasharp.Tests.Support.Bootstrap;

[AfterCommit]
internal sealed record FullStackOrderCommittedEvent(string Reference, string Actor);
