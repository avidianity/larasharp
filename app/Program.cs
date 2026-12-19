using Larasharp.Host.Routes.Console;
using Larasharp.Platform.Console;

var root = ProjectRoot.Find(Directory.GetCurrentDirectory());
var line = CommandLine.Create(root);
new ConsoleRoutes(root).Register(line);
return await line.RunAsync(args, Console.Out, Console.Error).ConfigureAwait(false);
