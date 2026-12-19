namespace Larasharp.Platform.Authorization;

public sealed class SystemActor(string operation) : AccessActor(operation);
