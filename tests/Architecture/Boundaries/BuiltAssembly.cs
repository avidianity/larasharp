using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>The compiled assembly of a package: who may see its internals, what those are, and what it uses of other assemblies.</summary>
internal sealed record BuiltAssembly(string[] Friends, IReadOnlySet<string> Internals, IReadOnlySet<string> Uses)
{
    /// <summary>The tests run from <c>bin/Debug/net11.0/</c>, and the packages are built in the same configuration.</summary>
    private static readonly string Configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;

    private static readonly Lazy<IReadOnlyDictionary<string, BuiltAssembly>> Loaded = new(static () =>
        FrameworkPackage.All.Values.ToDictionary(static package => package.Name, Read, StringComparer.Ordinal));

    /// <summary>The assembly of each framework package, by the name of the package.</summary>
    internal static IReadOnlyDictionary<string, BuiltAssembly> All => Loaded.Value;

    private static BuiltAssembly Read(FrameworkPackage package)
    {
        var project = Path.GetFileNameWithoutExtension(package.ProjectPath);
        var path = $"framework/{package.Name}/bin/{Configuration}/{package.Property("TargetFramework") ?? "net11.0"}/{package.Property("AssemblyName") ?? project}.dll";
        var full = Path.Combine(Repository.Root, path);
        Assert.True(File.Exists(full), $"{path} does not exist. Build Larasharp.slnx before the architecture tests.");
        using var file = new PEReader(File.OpenRead(full));
        var reader = file.GetMetadataReader();
        return new([.. ReadFriends(reader)], ReadInternals(reader).ToHashSet(StringComparer.Ordinal), ReadUses(reader).ToHashSet(StringComparer.Ordinal));
    }

    private static IEnumerable<string> ReadFriends(MetadataReader reader)
    {
        foreach (var attribute in reader.GetAssemblyDefinition().GetCustomAttributes().Select(reader.GetCustomAttribute))
        {
            if (attribute.Constructor.Kind != HandleKind.MemberReference)
                continue;
            var parent = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
            if (SignatureNames.Of(reader, parent) != "System.Runtime.CompilerServices.InternalsVisibleToAttribute")
                continue;
            var value = reader.GetBlobReader(attribute.Value);
            value.ReadUInt16();
            yield return value.ReadSerializedString()!.Split(',')[0].Trim();
        }
    }

    private static IEnumerable<string> ReadInternals(MetadataReader reader)
    {
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            var name = SignatureNames.Of(reader, handle);
            if (IsInternal(reader, type))
                yield return name;
            foreach (var method in type.GetMethods().Select(reader.GetMethodDefinition))
            {
                if (IsInternal((int)method.Attributes))
                    yield return SignatureNames.Member(reader, name, method.Name, method.DecodeSignature(SignatureNames.Provider, null));
            }
            foreach (var field in type.GetFields().Select(reader.GetFieldDefinition))
            {
                if (IsInternal((int)field.Attributes))
                    yield return SignatureNames.Member(reader, name, field.Name, field.DecodeSignature(SignatureNames.Provider, null));
            }
        }
    }

    private static IEnumerable<string> ReadUses(MetadataReader reader)
    {
        foreach (var handle in reader.TypeReferences)
            yield return SignatureNames.Of(reader, handle);
        foreach (var member in reader.MemberReferences.Select(reader.GetMemberReference))
        {
            var type = SignatureNames.Of(reader, member.Parent).Split('<')[0];
            yield return member.GetKind() == MemberReferenceKind.Field
                ? SignatureNames.Member(reader, type, member.Name, member.DecodeFieldSignature(SignatureNames.Provider, null))
                : SignatureNames.Member(reader, type, member.Name, member.DecodeMethodSignature(SignatureNames.Provider, null));
        }
    }

    private static bool IsInternal(MetadataReader reader, TypeDefinition type) => (type.Attributes & System.Reflection.TypeAttributes.VisibilityMask) switch
    {
        System.Reflection.TypeAttributes.Public => false,
        System.Reflection.TypeAttributes.NestedPublic or System.Reflection.TypeAttributes.NestedFamily or System.Reflection.TypeAttributes.NestedFamORAssem =>
            IsInternal(reader, reader.GetTypeDefinition(type.GetDeclaringType())),
        _ => true,
    };

    /// <summary>Methods and fields have the same values for their access: 4 is protected, 5 protected internal and 6 public.</summary>
    private static bool IsInternal(int attributes) => (attributes & (int)System.Reflection.MethodAttributes.MemberAccessMask) < 4;
}
