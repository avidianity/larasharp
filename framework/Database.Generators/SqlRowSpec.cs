using System.Collections.Immutable;

namespace Larasharp.Framework.Database.Generators;

internal sealed class SqlRowSpec : IEquatable<SqlRowSpec>
{
    public SqlRowSpec(
        string? @namespace,
        ImmutableArray<string> containingDeclarations,
        string typeKeyword,
        string typeName,
        string hintName,
        ImmutableArray<SqlRowMember> members,
        string? diagnosticId,
        string? diagnosticMessage)
    {
        Namespace = @namespace;
        ContainingDeclarations = containingDeclarations;
        TypeKeyword = typeKeyword;
        TypeName = typeName;
        HintName = hintName;
        Members = members;
        DiagnosticId = diagnosticId;
        DiagnosticMessage = diagnosticMessage;
    }

    public string? Namespace { get; }
    public ImmutableArray<string> ContainingDeclarations { get; }
    public string TypeKeyword { get; }
    public string TypeName { get; }
    public string HintName { get; }
    public ImmutableArray<SqlRowMember> Members { get; }
    public string? DiagnosticId { get; }
    public string? DiagnosticMessage { get; }

    public bool Equals(SqlRowSpec? other)
    {
        if (other is null
            || Namespace != other.Namespace
            || TypeKeyword != other.TypeKeyword
            || TypeName != other.TypeName
            || HintName != other.HintName
            || DiagnosticId != other.DiagnosticId
            || DiagnosticMessage != other.DiagnosticMessage
            || !ContainingDeclarations.SequenceEqual(other.ContainingDeclarations))
        {
            return false;
        }
        return Members.SequenceEqual(other.Members);
    }

    public override bool Equals(object? obj) => Equals(obj as SqlRowSpec);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = StringComparer.Ordinal.GetHashCode(HintName);
            hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(TypeName);
            hash = (hash * 397) ^ Members.Length;
            hash = (hash * 397) ^ (DiagnosticId is null ? 0 : StringComparer.Ordinal.GetHashCode(DiagnosticId));
            return hash;
        }
    }
}
