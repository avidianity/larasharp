using Larasharp.App.Console;
using Larasharp.Framework.Console;

var root = ProjectRoot.Find(Directory.GetCurrentDirectory());
var line = CommandRegistry.Create(root);
new ConsoleKernel(root).Register(line);
return await line.RunAsync(args, Console.Out, Console.Error).ConfigureAwait(false);
