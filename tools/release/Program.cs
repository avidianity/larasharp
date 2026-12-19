using Release;

try
{
    var repo = new Repository(Directory.GetCurrentDirectory());
    switch (args)
    {
        case ["self-test"]:
            Checks.Run();
            break;
        case ["image", var repository]:
            repo.BuildImage(repository);
            break;
        case ["version"]:
            Console.WriteLine(repo.Next());
            break;
        case ["release:patch", var commit, var from] when from.StartsWith("--from=", StringComparison.Ordinal):
            Console.WriteLine(repo.Patch(commit, from[7..]));
            break;
        default:
            Console.Error.WriteLine("Expected version, image <repository>, self-test or release:patch <sha> --from=vX.Y.Z");
            return 2;
    }
    return 0;
}
catch (InvalidOperationException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
