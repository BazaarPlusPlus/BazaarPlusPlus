using System.Runtime.CompilerServices;

namespace RuntimeIntegration.Tests;

internal static class UnityFixture
{
    // Unity's equality operator treats zero-initialized MonoBehaviours as destroyed.
    // Only managed fields and methods may be accessed on these fixtures.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_CachedPtr")]
    private static extern ref IntPtr CachedPtr(UnityEngine.Object instance);

    internal static object Create(Type type)
    {
        var instance = RuntimeHelpers.GetUninitializedObject(type);
        if (instance is UnityEngine.Object)
            CachedPtr((UnityEngine.Object)instance) = 1;
        return instance;
    }

    internal static T Create<T>()
        where T : class => (T)Create(typeof(T));
}
