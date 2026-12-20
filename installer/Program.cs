using Larasharp.Installer;

return await InstallerApp.RunAsync(
    args,
    Console.In,
    Console.Out,
    Console.Error,
    Directory.GetCurrentDirectory(),
    !Console.IsInputRedirected).ConfigureAwait(false);
