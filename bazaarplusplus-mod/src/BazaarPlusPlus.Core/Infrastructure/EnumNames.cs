namespace BazaarPlusPlus.Infrastructure;

public static class EnumNames
{
    public static string Get<T>(T value)
        where T : struct, Enum =>
        Cache<T>.Names.TryGetValue(value, out var name) ? name : value.ToString();

    private static class Cache<T>
        where T : struct, Enum
    {
        internal static readonly Dictionary<T, string> Names = Enum.GetValues(typeof(T))
            .Cast<T>()
            .Distinct()
            .ToDictionary(value => value, value => value.ToString());
    }
}
