namespace Larasharp.Framework.Authorization;

public sealed class SystemActor(string operation) : AccessActor(operation);
