#nullable enable
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Architecture.Tests;
using Mono.Cecil.Cil;
using Xunit;
using Cecil = Mono.Cecil;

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
        var interopTypes = DiscoverInteropTypes(interopPath);
        var proxyNames = interopTypes.ValueTypeProxyNames;
        Assert.True(
            proxyNames.Count > 0,
            $"No managed Il2CppSystem.ValueType proxy classes were discovered in '{interopPath}'."
        );

        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var signatures = new IlSignatureNames(
            reader,
            new TypeNames(reader, reader.GetString(reader.GetAssemblyDefinition().Name))
        );
        var violations = new List<string>();

        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            if (member.GetKind() != MemberReferenceKind.Method)
                continue;

            var owner = signatures.Type(member.Parent);
            if (owner == null || !IsCheckedOwner(owner, interopTypes.AllTypeNames))
                continue;

            // Zero-argument reads such as get_Values, GetEnumerator, get_Key, and get_Value
            // have no generic argument position and remain explicitly allowed.
            var signature = member.DecodeMethodSignature(signatures, null);
            var genericArguments = signature
                .ParameterTypes.Select((parameter, index) => (parameter, index))
                .Where(item =>
                    TypeParameterIndices(item.parameter)
                        .Any(index =>
                            index >= 0
                            && index < owner.Arguments.Length
                            && IsValueTypeProxy(owner.Arguments[index], proxyNames)
                        )
                )
                .Select(item => $"arg{item.index}={item.parameter}")
                .ToArray();
            if (genericArguments.Length > 0)
                violations.Add(
                    $"{owner}::{reader.GetString(member.Name)}({string.Join(", ", genericArguments)})"
                );
        }

        for (var row = 1; row <= reader.GetTableRowCount(TableIndex.MethodSpec); row++)
        {
            var handle = MetadataTokens.MethodSpecificationHandle(row);
            var specification = reader.GetMethodSpecification(handle);
            if (specification.Method.Kind != HandleKind.MemberReference)
                continue;
            var member = reader.GetMemberReference((MemberReferenceHandle)specification.Method);
            if (member.GetKind() != MemberReferenceKind.Method)
                continue;
            var owner = signatures.Type(member.Parent);
            if (owner == null || !IsInteropOwner(owner, interopTypes.AllTypeNames))
                continue;
            var method = member.DecodeMethodSignature(signatures, null);
            var instantiation = specification.DecodeSignature(signatures, null);
            var genericArguments = method
                .ParameterTypes.Select((parameter, index) => (parameter, index))
                .Where(item =>
                    MethodParameterIndices(item.parameter)
                        .Any(genericIndex =>
                            genericIndex >= 0
                            && genericIndex < instantiation.Length
                            && IsValueTypeProxy(instantiation[genericIndex], proxyNames)
                        )
                )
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
        using var module = Cecil.ModuleDefinition.ReadModule(HostPath());
        var body = module
            .GetType("BazaarPlusPlus.Android.GameInterop.AndroidGameFont")
            .Methods.Single(m => m.Name == "Dispose")
            .Body.Instructions;
        var destroy = body.First(op =>
            op.Operand
                is Cecil.MethodReference
                {
                    Name: "Destroy" or "DestroyImmediate",
                    DeclaringType.FullName: "UnityEngine.Object"
                }
        );
        foreach (
            var (owner, setter) in new[]
            {
                ("Il2CppTMPro.TMP_Asset", "set_material"),
                ("Il2CppTMPro.TMP_FontAsset", "set_atlasTextures"),
            }
        )
        {
            var write = body.Single(op =>
                op.Operand is Cecil.MethodReference method
                && method.Name == setter
                && method.DeclaringType.FullName == owner
            );
            Assert.Equal(Code.Ldnull, write.Previous.OpCode.Code);
            Assert.True(write.Offset < destroy.Offset);
        }
    }

    [Fact]
    public void HostNeverMaterializesTheWholeCardMap() =>
        Assert.DoesNotContain(
            CompiledAssembly.Load(HostPath()).Types.SelectMany(t => t.Instructions),
            op => op.TargetMember == "GetCardMap"
        );

    // Verified against Android 13269 libunity.so: Unity IL2CPP strips these ICalls even though
    // Il2CppInterop exposes unstripped-stub wrappers that fail with MissingIl2CppInternalCallException.
    [Fact]
    public void No_stripped_android_unity_icall_is_referenced()
    {
        var path = HostPath();
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var names = new SignatureNames();

        var forbidden = new HashSet<(string Owner, string Name)>
        {
            ("UnityEngine.Screen", "get_sleepTimeout"),
            ("UnityEngine.Application", "GetStackTraceLogType"),
            ("UnityEngine.Application", "set_runInBackground"),
            ("UnityEngine.Application", "get_backgroundLoadingPriority"),
            ("UnityEngine.Application", "set_backgroundLoadingPriority"),
            ("UnityEngine.Input", "get_anyKeyDown"),
            ("UnityEngine.Input", "get_mousePositionDelta"),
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
            .Where(member =>
                forbidden.Contains(member)
                || member.Owner == "UnityEngine.QualitySettings"
                    && (
                        member.Name.StartsWith("get_shadow", StringComparison.Ordinal)
                        || member.Name.StartsWith("set_shadow", StringComparison.Ordinal)
                        || member.Name
                            is "get_globalTextureMipmapLimit"
                                or "set_globalTextureMipmapLimit"
                                or "get_anisotropicFiltering"
                                or "set_anisotropicFiltering"
                                or "get_softParticles"
                                or "set_softParticles"
                                or "get_realtimeReflectionProbes"
                                or "set_realtimeReflectionProbes"
                    )
            )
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
        var path = HostPath();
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

    [Fact]
    public void Composition_passes_its_deferral_argument_to_the_upload_pump()
    {
        using var module = Cecil.ModuleDefinition.ReadModule(HostPath());
        var tick = module
            .GetType("BazaarPlusPlus.Android.AndroidComposition")
            .Methods.Single(m => m.Name == "Tick");
        var call = Assert.Single(
            tick.Body.Instructions,
            i =>
                i.Operand
                    is Cecil.MethodReference
                    {
                        Name: "Tick",
                        DeclaringType.FullName: "BazaarPlusPlus.Game.Upload.UploadPump"
                    }
        );
        Assert.Equal("deferBackground", tick.Parameters[1].Name);
        Assert.Equal(Code.Ldarg_2, call.Previous.OpCode.Code);
    }

    [Fact]
    public void Stack_trace_setters_are_confined_to_the_guarded_startup_delegate()
    {
        using var module = Cecil.ModuleDefinition.ReadModule(HostPath());
        var setters = module
            .GetTypes()
            .SelectMany(t => t.Methods)
            .Where(m => m.HasBody)
            .SelectMany(m =>
                m.Body.Instructions.Where(i =>
                        i.Operand
                            is Cecil.MethodReference
                            {
                                Name: "SetStackTraceLogType",
                                DeclaringType.FullName: "UnityEngine.Application"
                            }
                    )
                    .Select(_ => m)
            )
            .ToArray();
        Assert.Equal(2, setters.Length);
        var policy = Assert.Single(setters.Distinct());
        var init = module
            .GetType("BazaarPlusPlus.Android.Host.AndroidHostRuntime")
            .Methods.Single(m => m.Name == "Initialize");
        var instructions = init.Body.Instructions;
        var label = Assert.Single(instructions, i => i.Operand as string == "stack_trace_policy");
        var guarded = instructions
            .SkipWhile(i => i != label)
            .TakeWhile(i => i.Operand is not Cecil.MethodReference { Name: "StartInteraction" })
            .ToArray();
        Assert.Contains(guarded, i => i.OpCode.Code == Code.Ldftn && i.Operand == policy);
        Assert.Equal(
            "Guarded",
            Assert
                .IsAssignableFrom<Cecil.MethodReference>(
                    guarded.Last(i => i.OpCode.Code == Code.Call).Operand
                )
                .Name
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

    private sealed record InteropTypeCatalog(
        HashSet<string> AllTypeNames,
        HashSet<string> ValueTypeProxyNames
    );

    private static InteropTypeCatalog DiscoverInteropTypes(string interopPath)
    {
        var bases = new Dictionary<string, string?>(StringComparer.Ordinal);
        var allTypeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(interopPath, "*.dll"))
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                continue;
            var reader = pe.GetMetadataReader();
            var names = new TypeNames(
                reader,
                reader.GetString(reader.GetAssemblyDefinition().Name)
            );
            var signatures = new IlSignatureNames(reader, names);
            foreach (var handle in reader.TypeDefinitions)
            {
                var definition = reader.GetTypeDefinition(handle);
                if (
                    (definition.Attributes & TypeAttributes.ClassSemanticsMask)
                        != TypeAttributes.Class
                    || definition.BaseType.IsNil
                )
                    continue;
                var name = names.Definition(handle);
                allTypeNames.Add(name.FullName);
                bases[name.FullName] = signatures.Type(definition.BaseType)?.Name;
            }
        }
        var proxyNames = bases
            .Keys.Where(name => !name.StartsWith(NullableTypePrefix, StringComparison.Ordinal))
            .Where(name => InheritsIl2CppValueType(name, bases))
            .ToHashSet(StringComparer.Ordinal);
        return new(allTypeNames, proxyNames);
    }

    private static bool InheritsIl2CppValueType(
        string type,
        IReadOnlyDictionary<string, string?> bases
    )
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var current = type; bases.TryGetValue(current, out var parent); )
        {
            if (!visited.Add(current))
                return false;
            if (parent == "Il2CppSystem.ValueType")
                return true;
            if (parent == null)
                return false;
            current = parent;
        }
        return false;
    }

    private static bool IsInteropOwner(IlTypeUse owner, IReadOnlySet<string> interopTypeNames) =>
        (
            owner.Name.StartsWith("Il2Cpp", StringComparison.Ordinal)
            || interopTypeNames.Contains(owner.Name)
        ) && !owner.Name.StartsWith("Il2CppInterop.Runtime.", StringComparison.Ordinal);

    private static bool IsCheckedOwner(IlTypeUse owner, IReadOnlySet<string> interopTypeNames) =>
        owner.Arguments.Length > 0 && IsInteropOwner(owner, interopTypeNames);

    private static bool IsValueTypeProxy(IlTypeUse type, IReadOnlySet<string> proxyNames) =>
        proxyNames.Contains(type.Name);

    private static IEnumerable<int> TypeParameterIndices(IlTypeUse type)
    {
        if (type.Name.StartsWith('!') && !type.Name.StartsWith("!!", StringComparison.Ordinal))
            if (int.TryParse(type.Name.AsSpan(1), out var index))
                yield return index;
        foreach (var argument in type.Arguments)
        foreach (var index in TypeParameterIndices(argument))
            yield return index;
        if (type.Element is { } element)
            foreach (var index in TypeParameterIndices(element))
                yield return index;
    }

    private static IEnumerable<int> MethodParameterIndices(IlTypeUse type)
    {
        if (type.Name.StartsWith("!!", StringComparison.Ordinal))
            if (int.TryParse(type.Name.AsSpan(2), out var index))
                yield return index;
        foreach (var argument in type.Arguments)
        foreach (var index in MethodParameterIndices(argument))
            yield return index;
        if (type.Element is { } element)
            foreach (var index in MethodParameterIndices(element))
                yield return index;
    }

    private sealed record IlTypeUse(
        string Name,
        ImmutableArray<IlTypeUse> Arguments,
        bool ByReference = false,
        IlTypeUse? Element = null
    )
    {
        public override string ToString() =>
            (Element is null ? Name : Element.ToString() + Name)
            + (Arguments.Length == 0 ? string.Empty : $"<{string.Join(",", Arguments)}>")
            + (ByReference ? "&" : string.Empty);
    }

    private sealed class IlSignatureNames(MetadataReader reader, TypeNames names)
        : ISignatureTypeProvider<IlTypeUse, object?>
    {
        public IlTypeUse GetPrimitiveType(PrimitiveTypeCode typeCode) =>
            new(typeCode.ToString(), []);

        public IlTypeUse GetTypeFromDefinition(
            MetadataReader metadata,
            TypeDefinitionHandle handle,
            byte rawTypeKind
        ) => new(names.Definition(handle).FullName, []);

        public IlTypeUse GetTypeFromReference(
            MetadataReader metadata,
            TypeReferenceHandle handle,
            byte rawTypeKind
        ) => new(names.Reference(handle).FullName, []);

        public IlTypeUse GetTypeFromSpecification(
            MetadataReader metadata,
            object? genericContext,
            TypeSpecificationHandle handle,
            byte rawTypeKind
        ) => metadata.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public IlTypeUse GetGenericInstantiation(
            IlTypeUse genericType,
            ImmutableArray<IlTypeUse> typeArguments
        ) => new(genericType.Name, typeArguments);

        public IlTypeUse GetSZArrayType(IlTypeUse elementType) =>
            new("[]", [], Element: elementType);

        public IlTypeUse GetArrayType(IlTypeUse elementType, ArrayShape shape) =>
            new("[*]", [], Element: elementType);

        public IlTypeUse GetByReferenceType(IlTypeUse elementType) =>
            elementType with
            {
                ByReference = true,
            };

        public IlTypeUse GetPointerType(IlTypeUse elementType) =>
            new("*", [], Element: elementType);

        public IlTypeUse GetPinnedType(IlTypeUse elementType) => elementType;

        public IlTypeUse GetGenericMethodParameter(object? genericContext, int index) =>
            new("!!" + index, []);

        public IlTypeUse GetGenericTypeParameter(object? genericContext, int index) =>
            new("!" + index, []);

        public IlTypeUse GetFunctionPointerType(MethodSignature<IlTypeUse> signature) =>
            new("method*", []);

        public IlTypeUse GetModifiedType(
            IlTypeUse modifier,
            IlTypeUse unmodifiedType,
            bool isRequired
        ) => unmodifiedType;

        internal IlTypeUse? Type(EntityHandle handle) =>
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
