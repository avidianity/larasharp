using Larasharp.Host;
using Larasharp.Host.Http;

var root = ProjectRoot.Find(Directory.GetCurrentDirectory());
var line = CommandLine.Create(root);
RuntimeSetup.Register(line, root);
line.Register("contract:generate {file?}", CommandLine.Message(ContractCommand.Generate), Generate);
line.Register("contract:check {--snapshot=} {--released=}", CommandLine.Message(ContractCommand.Check), Check);
line.Register("serve {--urls=}", CommandLine.Message("serve"), Serve);
return await line.RunAsync(args, Console.Out, Console.Error).ConfigureAwait(false);

async Task Serve(Arguments arguments, TextWriter output)
{
    var urls = arguments.Get("urls");
    using var app = Api.Create(urls is null ? [] : ["--urls", urls], root);
    await app.StartAsync().ConfigureAwait(false);
    await app.WaitForShutdownAsync().ConfigureAwait(false);
}

Task Generate(Arguments arguments, TextWriter output) =>
    RunContract([ContractCommand.Generate, Snapshot(arguments.Get("file"))], output);

Task Check(Arguments arguments, TextWriter output)
{
    List<string> command = [ContractCommand.Check, "--snapshot", Snapshot(arguments.Get("snapshot"))];
    if (arguments.Get("released") is { } released)
        command.AddRange(["--released", Path.GetFullPath(released, root)]);
    return RunContract(command, output);
}

string Snapshot(string? file) => Path.GetFullPath(file ?? Contract.SnapshotPath, root);

static async Task RunContract(IReadOnlyList<string> command, TextWriter output)
{
    using var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
    if (await ContractCommand.RunAsync(command, output, error, CancellationToken.None).ConfigureAwait(false) != 0)
        throw new InvalidDataException(error.ToString().TrimEnd());
}
