using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Larasharp.Framework.Database;
using Xunit;

namespace Larasharp.Tests.Architecture;

/// <summary>
/// The translator decides from the facts of a SQL fragment, for example whether it can raise an error. A plain string has no facts, so
/// code that formats a fragment into one loses them without a compiler message.
/// </summary>
public sealed class SqlFragmentUsageTests
{
    private const int GenericMethodSignature = 0x0A;
    private const int ClassType = 0x12;
    private const byte Call = 0x28;

    private static readonly string[] Fragments = ["SqlFragment", "TranslatedExpr"];
    private static readonly string[] TextWriters = ["AppendFormatted", "Append", "Join", "Concat"];

    [Fact]
    public void NoFragmentIsFormattedIntoAPlainString()
    {
        using var image = new PEReader(File.OpenRead(typeof(SqlTranslator).Assembly.Location));
        var metadata = image.GetMetadataReader();
        var lost = Enumerable.Range(1, metadata.GetTableRowCount(TableIndex.MethodSpec))
            .Where(row => WritesFragmentAsText(metadata, row))
            .SelectMany(row => FindCallers(image, metadata, 0x2B000000 | row));

        Assert.Equal(string.Empty, string.Join(", ", lost));
    }

    private static bool WritesFragmentAsText(MetadataReader metadata, int row)
    {
        var specification = metadata.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(row));
        if (specification.Method.Kind != HandleKind.MemberReference)
            return false;
        var method = metadata.GetMemberReference((MemberReferenceHandle)specification.Method);
        var signature = metadata.GetBlobReader(specification.Signature);
        return !IsMethodOf(metadata, method, nameof(Enumerable))
            && TextWriters.Contains(metadata.GetString(method.Name), StringComparer.Ordinal)
            && signature.ReadByte() == GenericMethodSignature
            && signature.ReadCompressedInteger() == 1
            && signature.ReadByte() == ClassType
            && signature.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } type
            && Fragments.Contains(metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)type).Name), StringComparer.Ordinal);
    }

    private static bool IsMethodOf(MetadataReader metadata, MemberReference method, string type) =>
        method.Parent.Kind == HandleKind.TypeReference
            && metadata.StringComparer.Equals(metadata.GetTypeReference((TypeReferenceHandle)method.Parent).Name, type);

    private static IEnumerable<string> FindCallers(PEReader image, MetadataReader metadata, int token)
    {
        byte[] call = [Call, .. BitConverter.GetBytes(token)];
        return metadata.MethodDefinitions
            .Select(metadata.GetMethodDefinition)
            .Where(method => method.RelativeVirtualAddress != 0
                && image.GetMethodBody(method.RelativeVirtualAddress).GetILBytes().AsSpan().IndexOf(call) >= 0)
            .Select(method => $"{NameOf(metadata, method.GetDeclaringType())}.{metadata.GetString(method.Name)}");
    }

    /// <summary>Returns the name of a type with the types around it, because the compiler puts a lambda into a nested type.</summary>
    private static string NameOf(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var type = metadata.GetTypeDefinition(handle);
        var outer = type.GetDeclaringType();
        return outer.IsNil ? metadata.GetString(type.Name) : $"{NameOf(metadata, outer)}.{metadata.GetString(type.Name)}";
    }
}
