using System.Runtime.CompilerServices;
using BazaarGameShared.Infra.Serialization;

namespace RuntimeIntegration.Tests;

internal static class BazaarSerializerTestBootstrap
{
    // The converter scans all loaded types once. Run it before runtime tests load Steamworks,
    // whose OptionValue layout prevents CoreCLR from enumerating its types.
    [ModuleInitializer]
    internal static void Initialize() =>
        RuntimeHelpers.RunClassConstructor(typeof(BazaarJsonDerivedTypeConverter).TypeHandle);
}
