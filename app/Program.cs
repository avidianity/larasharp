using Larasharp.App.Console;
using Larasharp.Framework.Console;

var root = ProjectRoot.Find(Directory.GetCurrentDirectory());
return await new ConsoleKernel(root).RunAsync(args, Console.Out, Console.Error).ConfigureAwait(false);
