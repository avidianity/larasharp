namespace Larasharp.Framework.Console.Contracts;

/// <summary>
/// Marks a command that speaks a protocol over standard input and output.
/// Logs and other console output go to standard error while it runs, and the command opens the streams itself.
/// </summary>
public interface IStandardStreamCommand : ICommand;
