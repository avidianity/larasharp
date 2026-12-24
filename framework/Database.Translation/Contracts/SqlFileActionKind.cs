namespace Larasharp.Framework.Database.Contracts;

/// <summary>Classifies what the translator did or would do for a target SQL file.</summary>
public enum SqlFileActionKind
{
    Created,
    Updated,
    Unchanged,
    Deleted,
    Handwritten,
    HandwrittenSourceChanged,
    Skipped,
}
