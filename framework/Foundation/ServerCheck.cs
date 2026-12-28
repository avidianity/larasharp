namespace Larasharp.Framework.Foundation;

/// <summary>Checks a package's selected services when the application runs on multiple servers.</summary>
public delegate void ServerCheck(IServiceProvider services, ServerIssues issues);
