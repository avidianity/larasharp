namespace Larasharp.Framework.Console.Contracts;

/// <summary>Defines a console command and the arguments it accepts.</summary>
public interface ICommand
{
    string Signature { get; }
    string Description { get; }

    Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken);
}
