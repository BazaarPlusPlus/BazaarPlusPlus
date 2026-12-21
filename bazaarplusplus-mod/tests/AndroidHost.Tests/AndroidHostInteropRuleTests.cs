#nullable enable
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Architecture.Tests;
using Xunit;

namespace AndroidHost.Tests;

// An int literal binds to the interop array's IntPtr overload, wrapping the literal as an address.
// Decode the signature here because the shared IL index drops primitive parameter types.
public sealed class AndroidHostInteropRuleTests
{
    private const string ArrayNamespace = "Il2CppInterop.Runtime.InteropTypes.Arrays";
    private const string NullableTypePrefix = "Il2CppSystem.Nullable";

    [Fact]
    public void No_il2cpp_value_type_proxy_reaches_a_generic_argument_position()
    {
        var path = HostPath();
        var interopPath = InteropPath();
        var proxyNames = DiscoverValueTypeProxyNames(interopPath);
        Assert.True(
            proxyNames.Count > 0,
            $"No managed Il2CppSystem.ValueType proxy classes were discovered in '{interopPath}'."
        );

        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var signatures = new IlSignatureNames(reader);
        var violations = new List<string>();

        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            if (member.GetKind() != MemberReferenceKind.Method)
                continue;

            var owner = signatures.Type(member.Parent);
            if (
                owner == null
                || !IsIl2CppGenericType(owner)
                || !proxyNames.Any(proxy => owner.Contains(proxy, StringComparison.Ordinal))
            )
                continue;

            var signature = member.DecodeMethodSignature(signatures, null);
            if (IsAllowedReadOnlyMember(reader.GetString(member.Name), signature))
                continue;
            var genericArguments = signature
                .ParameterTypes.Select((parameter, index) => (parameter, index))
                .Where(item => IsGenericParameter(item.parameter))
                .Select(item => $"arg{item.index}={item.parameter}")
                .ToArray();
            if (genericArguments.Length > 0)
                violations.Add(
                    $"{owner}::{reader.GetString(member.Name)}({string.Join(", ", genericArguments)})"
                );
        }

        Assert.True(
            violations.Count == 0,
            "Do not pass Il2CppSystem.ValueType proxy classes to IL2CPP generic method parameters:\n  "
                + string.Join("\n  ", violations.OrderBy(value => value, StringComparer.Ordinal))
        );
    }

    [Fact]
    public void No_il2cpp_nullable_value_or_has_value_is_referenced_by_the_host()
    {
        var host = CompiledAssembly.Load(HostPath());
        var violations = host
            .Types.SelectMany(type => type.Instructions)
            .Where(instruction =>
                instruction.IsMemberAccess
                && instruction.TargetType?.FullName.StartsWith(
                    NullableTypePrefix,
                    StringComparison.Ordinal
                ) == true
                && instruction.TargetMember is "get_Value" or "get_HasValue"
            )
            .Select(instruction => instruction.ToString())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "Do not call Il2CppSystem.Nullable getters in the Android host:\n  "
                + string.Join("\n  ", violations)
        );
    }

    // TMP_FontAsset.OnDestroy destroys its material and atlas textures, and the host's font copy
    // shares both with the game's font.
    [Fact]
    public void The_font_copy_lets_go_of_the_shared_material_and_atlas_before_it_is_destroyed()
    {
        var path = typeof(AndroidHostInteropRuleTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppAndroidHostAssembly")
            .Value!;
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var names = new SignatureNames();

        var setters = reader
            .MemberReferences.Select(reader.GetMemberReference)
            .Select(member =>
                (
                    Owner: OwnerName(reader, member.Parent, names),
                    Name: reader.GetString(member.Name)
                )
            )
            .ToHashSet();

        Assert.Contains(("Il2CppTMPro.TMP_Asset", "set_material"), setters);
        Assert.Contains(("Il2CppTMPro.TMP_FontAsset", "set_atlasTextures"), setters);
    }

    // Verified against Android 13269 libunity.so: Unity IL2CPP strips these ICalls even though
    // Il2CppInterop exposes unstripped-stub wrappers that fail with MissingIl2CppInternalCallException.
    [Fact]
    public void No_stripped_android_unity_icall_is_referenced()
    {
        var path = typeof(AndroidHostInteropRuleTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppAndroidHostAssembly")
            .Value!;
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var names = new SignatureNames();

        var forbidden = new HashSet<(string Owner, string Name)>
        {
            ("UnityEngine.Renderer", "get_forceRenderingOff"),
            ("UnityEngine.Renderer", "set_forceRenderingOff"),
            ("UnityEngine.SystemInfo", "get_supportsAsyncGPUReadback"),
            ("UnityEngine.Rendering.AsyncGPUReadback", "Request"),
            ("UnityEngine.MaterialPropertyBlock", "HasFloat"),
        };

        var violations = reader
            .MemberReferences.Select(reader.GetMemberReference)
            .Select(member =>
                (
                    Owner: OwnerName(reader, member.Parent, names) ?? string.Empty,
                    Name: reader.GetString(member.Name)
                )
            )
            .Where(forbidden.Contains)
            .Distinct()
            .OrderBy(member => member.Owner, StringComparer.Ordinal)
            .ThenBy(member => member.Name, StringComparer.Ordinal)
            .Select(member => $"{member.Owner}::{member.Name}")
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "Do not call Unity APIs whose ICalls are stripped from Android libunity.so:\n  "
                + string.Join("\n  ", violations)
        );
    }

    [Fact]
    public void No_interop_array_is_constructed_over_a_raw_pointer()
    {
        var path = typeof(AndroidHostInteropRuleTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppAndroidHostAssembly")
            .Value!;
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var names = new SignatureNames();

        var arrayConstructors = 0;
        var violations = new List<string>();
        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            if (reader.GetString(member.Name) != ".ctor")
                continue;
            var owner = OwnerName(reader, member.Parent, names);
            if (owner == null || !owner.StartsWith(ArrayNamespace + ".", StringComparison.Ordinal))
                continue;
            arrayConstructors++;
            var signature = member.DecodeMethodSignature(names, null);
            if (signature.ParameterTypes is ["System.IntPtr"])
                violations.Add($"{owner}::.ctor(System.IntPtr)");
        }

        Assert.True(arrayConstructors > 0, "the host constructs no interop array");
        Assert.True(
            violations.Count == 0,
            "Size an interop array with a long (new Il2CppStringArray(0L)), never an int literal:\n  "
                + string.Join("\n  ", violations)
        );
    }

    private static string HostPath() =>
        typeof(AndroidHostInteropRuleTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppAndroidHostAssembly")
            .Value!;

    private static string InteropPath() =>
        Path.GetFullPath(
            typeof(AndroidHostInteropRuleTests)
                .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "BppInteropPath")
                .Value!
        );

    private static HashSet<string> DiscoverValueTypeProxyNames(string interopPath)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(interopPath, "Il2Cpp*.dll"))
        {
            var assembly = LoadInteropAssembly(path);
            foreach (var type in GetTypes(assembly))
            {
                if (
                    type.IsClass
                    && !type.IsValueType
                    && !type.FullName!.StartsWith(NullableTypePrefix, StringComparison.Ordinal)
                    && InheritsIl2CppValueType(type)
                )
                    result.Add(type.FullName);
            }
        }
        return result;
    }

    private static Assembly LoadInteropAssembly(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return AppDomain
                .CurrentDomain.GetAssemblies()
                .SingleOrDefault(assembly =>
                    string.Equals(assembly.Location, fullPath, StringComparison.OrdinalIgnoreCase)
                )
            ?? Assembly.LoadFrom(fullPath);
    }

    private static IEnumerable<Type> GetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            var errors = exception.LoaderExceptions.Where(error => error != null).ToArray();
            if (errors.Length > 0)
                throw new InvalidOperationException(
                    $"Could not inspect '{assembly.Location}'.\n"
                        + string.Join("\n", errors.Select(error => error!.Message)),
                    errors[0]
                );
            return exception.Types.Where(type => type != null).Cast<Type>();
        }
    }

    private static bool InheritsIl2CppValueType(Type type)
    {
        for (var current = type.BaseType; current != null; current = current.BaseType)
            if (current.FullName == "Il2CppSystem.ValueType")
                return true;
        return false;
    }

    private static bool IsIl2CppGenericType(string type) =>
        type.StartsWith("Il2Cpp", StringComparison.Ordinal) && type.Contains('<');

    private static bool IsGenericParameter(string type) =>
        type.TrimEnd('&').StartsWith('!') && !type.StartsWith("!!", StringComparison.Ordinal);

    private static bool IsAllowedReadOnlyMember(string name, MethodSignature<string> signature) =>
        signature.ParameterTypes.Length == 0
        && name is "get_Values" or "GetEnumerator" or "get_Key" or "get_Value";

    private sealed class IlSignatureNames(MetadataReader reader)
        : ISignatureTypeProvider<string, object?>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();

        public string GetTypeFromDefinition(
            MetadataReader metadata,
            TypeDefinitionHandle handle,
            byte rawTypeKind
        )
        {
            var definition = metadata.GetTypeDefinition(handle);
            return $"{metadata.GetString(definition.Namespace)}.{metadata.GetString(definition.Name)}";
        }

        public string GetTypeFromReference(
            MetadataReader metadata,
            TypeReferenceHandle handle,
            byte rawTypeKind
        )
        {
            var reference = metadata.GetTypeReference(handle);
            var name = metadata.GetString(reference.Name);
            return reference.ResolutionScope.Kind == HandleKind.TypeReference
                ? $"{GetTypeFromReference(metadata, (TypeReferenceHandle)reference.ResolutionScope, rawTypeKind)}+{name}"
                : $"{metadata.GetString(reference.Namespace)}.{name}";
        }

        public string GetTypeFromSpecification(
            MetadataReader metadata,
            object? genericContext,
            TypeSpecificationHandle handle,
            byte rawTypeKind
        ) => metadata.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public string GetGenericInstantiation(
            string genericType,
            ImmutableArray<string> typeArguments
        ) => $"{genericType}<{string.Join(",", typeArguments)}>";

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[*]";

        public string GetByReferenceType(string elementType) => elementType + "&";

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPinnedType(string elementType) => elementType;

        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;

        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;

        public string GetFunctionPointerType(MethodSignature<string> signature) => "method*";

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) =>
            unmodifiedType;

        internal string? Type(EntityHandle handle) =>
            handle.Kind switch
            {
                HandleKind.TypeDefinition => GetTypeFromDefinition(
                    reader,
                    (TypeDefinitionHandle)handle,
                    0
                ),
                HandleKind.TypeReference => GetTypeFromReference(
                    reader,
                    (TypeReferenceHandle)handle,
                    0
                ),
                HandleKind.TypeSpecification => GetTypeFromSpecification(
                    reader,
                    null,
                    (TypeSpecificationHandle)handle,
                    0
                ),
                _ => null,
            };
    }

    private static string? OwnerName(
        MetadataReader reader,
        EntityHandle parent,
        SignatureNames names
    ) =>
        parent.Kind switch
        {
            HandleKind.TypeReference => names.GetTypeFromReference(
                reader,
                (TypeReferenceHandle)parent,
                0
            ),
            HandleKind.TypeSpecification => reader
                .GetTypeSpecification((TypeSpecificationHandle)parent)
                .DecodeSignature(names, null),
            _ => null,
        };

    private sealed class SignatureNames : ISignatureTypeProvider<string, object?>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) =>
            typeCode switch
            {
                PrimitiveTypeCode.IntPtr => "System.IntPtr",
                PrimitiveTypeCode.Int64 => "System.Int64",
                PrimitiveTypeCode.Int32 => "System.Int32",
                _ => "System." + typeCode,
            };

        public string GetTypeFromDefinition(
            MetadataReader metadata,
            TypeDefinitionHandle handle,
            byte rawTypeKind
        )
        {
            var definition = metadata.GetTypeDefinition(handle);
            return $"{metadata.GetString(definition.Namespace)}.{metadata.GetString(definition.Name)}";
        }

        public string GetTypeFromReference(
            MetadataReader metadata,
            TypeReferenceHandle handle,
            byte rawTypeKind
        )
        {
            var reference = metadata.GetTypeReference(handle);
            return $"{metadata.GetString(reference.Namespace)}.{metadata.GetString(reference.Name)}";
        }

        public string GetTypeFromSpecification(
            MetadataReader metadata,
            object? genericContext,
            TypeSpecificationHandle handle,
            byte rawTypeKind
        ) => metadata.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public string GetGenericInstantiation(
            string genericType,
            ImmutableArray<string> typeArguments
        ) => genericType;

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[*]";

        public string GetByReferenceType(string elementType) => elementType + "&";

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPinnedType(string elementType) => elementType;

        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;

        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;

        public string GetFunctionPointerType(MethodSignature<string> signature) => "method*";

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) =>
            unmodifiedType;
    }
}
