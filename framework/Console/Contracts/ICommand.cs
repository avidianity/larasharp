namespace Larasharp.Framework.Console.Contracts;

/// <summary>Defines a console command and the arguments it accepts.</summary>
public interface ICommand
{
    Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken);
}
