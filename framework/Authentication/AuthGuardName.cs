namespace Larasharp.Framework.Authentication;

/// <summary>Names a registered guard so configuration can validate it without constructing the guard.</summary>
public sealed record AuthGuardName(string Name);
