#nullable enable
namespace BazaarPlusPlus.Core.GameAuth;

public enum BppGameAuthProvider
{
    Legacy = 0,
    Sdk = 1,
}

/// <summary>Game-session values read synchronously on the host main thread before any await.</summary>
public sealed class BppGameAuthSnapshot
{
    public BppGameAuthSnapshot(string accessToken, string platform, string flavor)
        : this(accessToken, platform, flavor, BppGameAuthProvider.Legacy) { }

    private BppGameAuthSnapshot(
        string accessToken,
        string platform,
        string flavor,
        BppGameAuthProvider authProvider
    )
    {
        AccessToken = accessToken ?? throw new ArgumentNullException(nameof(accessToken));
        Platform = platform ?? throw new ArgumentNullException(nameof(platform));
        Flavor = flavor ?? throw new ArgumentNullException(nameof(flavor));
        AuthProvider = authProvider;
    }

    public static BppGameAuthSnapshot ForSdk(string accessToken) =>
        new(accessToken, string.Empty, string.Empty, BppGameAuthProvider.Sdk);

    public string AccessToken { get; }
    public string Platform { get; }
    public string Flavor { get; }
    public BppGameAuthProvider AuthProvider { get; }
    public bool IsSdk => AuthProvider == BppGameAuthProvider.Sdk;
}

public delegate BppGameAuthSnapshot? BppGameAuthReader();
