using Larasharp.Host;

switch (args)
{
    case [] or ["list"] or ["--help"]:
        await Print(Console.Out, "commands.txt").ConfigureAwait(false);
        return 0;
    case ["serve", .. var options]:
        using (var app = Api.Create(options))
        {
            await app.StartAsync().ConfigureAwait(false);
            await app.WaitForShutdownAsync().ConfigureAwait(false);
        }
        return 0;
    default:
        await Print(Console.Error, "unknown.txt").ConfigureAwait(false);
        return 1;
}

static async Task Print(TextWriter output, string file)
{
    var path = Path.Combine(AppContext.BaseDirectory, "lang", "en", file);
    var message = await File.ReadAllTextAsync(path).ConfigureAwait(false);
    await output.WriteAsync(message).ConfigureAwait(false);
}
