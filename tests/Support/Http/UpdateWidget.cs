using Larasharp.Framework.Validation;

namespace Larasharp.Tests.Support.Http;

/// <summary>The PATCH input: absent fields stay, <c>null</c> clears, values replace.</summary>
internal sealed record UpdateWidget(PatchField<string> Name, PatchField<string?> Notes, PatchField<int> Quantity);
