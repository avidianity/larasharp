using Larasharp.Framework.Validation;

namespace Larasharp.Tests.Support.Http;

/// <summary>The PATCH input: absent fields stay, <c>null</c> clears, values replace.</summary>
internal sealed record UpdateWidget(Optional<string> Name, Optional<string?> Notes, Optional<int> Quantity);
