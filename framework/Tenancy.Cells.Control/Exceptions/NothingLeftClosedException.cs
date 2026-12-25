using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Exceptions;

/// <summary>
/// An action refuses to go on after its first change, and promises that nothing is left closed or half done.
/// Only an action throws it, after it checked that or opened everything again. Other operations can then run.
/// A shared helper cannot know what its caller closed, so it throws a <see cref="TenancyException"/>.
/// </summary>
/// <param name="message">Tells the operator why it refused, and what to do.</param>
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "The worker of the control tool handles it, and actions are internal too.")]
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "A refusal always explains itself.")]
internal sealed class NothingLeftClosedException(string message) : Exception(message);
