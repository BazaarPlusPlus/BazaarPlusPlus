#nullable enable
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BazaarPlusPlus.Core.GameAuth;
using BazaarPlusPlus.GameInterop;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class BazaarSdkAccountAuthCompatibilityTests
{
    static BazaarSdkAccountAuthCompatibilityTests()
    {
        var managed = typeof(BazaarSdkAccountAuthCompatibilityTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    [Fact]
    public void TryFormatProfileAccountId_rejects_empty_guid_and_preserves_valid_ids()
    {
        Assert.False(BppClientCacheBridge.TryFormatProfileAccountId(null, out _));
        Assert.False(BppClientCacheBridge.TryFormatProfileAccountId(Guid.Empty, out _));
        Assert.False(BppClientCacheBridge.TryFormatProfileAccountId(Guid.Empty.ToString(), out _));
        Assert.False(BppClientCacheBridge.TryFormatProfileAccountId("   ", out _));
        Assert.False(BppClientCacheBridge.TryFormatProfileAccountId(0L, out _));
        Assert.False(BppClientCacheBridge.TryFormatProfileAccountId(-5L, out _));

        var legacyGuid = Guid.Parse("12345678-1234-1234-1234-123456789abc");
        Assert.True(BppClientCacheBridge.TryFormatProfileAccountId(legacyGuid, out var guidText));
        Assert.Equal("12345678-1234-1234-1234-123456789abc", guidText);

        Assert.True(
            BppClientCacheBridge.TryFormatProfileAccountId(
                9_007_199_254_740_993L,
                out var bigIntText
            )
        );
        Assert.Equal("9007199254740993", bigIntText);

        Assert.True(
            BppClientCacheBridge.TryFormatProfileAccountId(long.MaxValue, out var maxIntText)
        );
        Assert.Equal("9223372036854775807", maxIntText);
    }

    [Fact]
    public void TryGetProfileAccountId_preserves_legacy_guid_and_falls_back_to_sdk_int64_on_staging()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var clientCacheType = runtime.GetType("TheBazaar.ClientCache", throwOnError: true)!;
        var profileType = runtime.GetType("TheBazaar.PlayerProfile", throwOnError: true)!;
        var profileObservable = clientCacheType
            .GetField("Profile", BindingFlags.Static | BindingFlags.Public)!
            .GetValue(null)!;
        var valueProp = profileObservable
            .GetType()
            .GetProperty("Value", BindingFlags.Instance | BindingFlags.Public)!;
        var previousProfile = valueProp.GetValue(profileObservable);

        var sessionType = runtime.GetType("TheBazaar.Auth.AccountSessionCoordinator", false);
        var servicesType = runtime.GetType("TheBazaar.AppFramework.Services", throwOnError: true)!;
        var serviceMap =
            (Dictionary<Type, object>)
                servicesType
                    .GetField("_serviceMap", BindingFlags.Static | BindingFlags.Public)!
                    .GetValue(null)!;

        object? existingSession = null;
        var hadExistingSession =
            sessionType != null && serviceMap.TryGetValue(sessionType, out existingSession);

        try
        {
            // 1. Legacy non-empty GUID is preserved verbatim on both runtimes.
            var legacyGuid = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            var profile = Activator.CreateInstance(profileType)!;
            profileType.GetField("AccountId")!.SetValue(profile, legacyGuid);
            valueProp.SetValue(profileObservable, profile);
            Assert.Equal(legacyGuid.ToString(), BppClientCacheBridge.TryGetProfileAccountId());

            // 2. Guid.Empty is treated as absent.
            profileType.GetField("AccountId")!.SetValue(profile, Guid.Empty);
            if (sessionType == null)
            {
                Assert.Null(BppClientCacheBridge.TryGetProfileAccountId());
                return;
            }

            serviceMap.Remove(sessionType);
            Assert.Null(BppClientCacheBridge.TryGetProfileAccountId());

            // 3. On Staging, Guid.Empty falls back to AccountSessionCoordinator.AccountId (long?).
            var (session, setAccountId, _) = CreateStagingSession(runtime, sessionType);
            serviceMap[sessionType] = session;

            setAccountId(null);
            Assert.Null(BppClientCacheBridge.TryGetProfileAccountId());

            setAccountId(0L);
            Assert.Null(BppClientCacheBridge.TryGetProfileAccountId());

            setAccountId(9_007_199_254_740_993L);
            Assert.Equal("9007199254740993", BppClientCacheBridge.TryGetProfileAccountId());
        }
        finally
        {
            valueProp.SetValue(profileObservable, previousProfile);
            if (sessionType != null)
            {
                if (hadExistingSession && existingSession != null)
                    serviceMap[sessionType] = existingSession;
                else
                    serviceMap.Remove(sessionType);
            }
        }
    }

    [Fact]
    public void BppGameAuthBridge_detects_runtime_and_reads_sdk_access_token_on_staging()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var sessionType = runtime.GetType("TheBazaar.Auth.AccountSessionCoordinator", false);

        if (sessionType == null)
        {
            Assert.True(BppGameAuthBridge.HasLegacyAuthRuntime());
            Assert.False(BppGameAuthBridge.HasSdkAuthRuntime());
            return;
        }

        Assert.False(BppGameAuthBridge.HasLegacyAuthRuntime());
        Assert.True(BppGameAuthBridge.HasSdkAuthRuntime());

        var servicesType = runtime.GetType("TheBazaar.AppFramework.Services", throwOnError: true)!;
        var serviceMap =
            (Dictionary<Type, object>)
                servicesType
                    .GetField("_serviceMap", BindingFlags.Static | BindingFlags.Public)!
                    .GetValue(null)!;

        var hadExisting = serviceMap.TryGetValue(sessionType, out var existing);
        try
        {
            serviceMap.Remove(sessionType);
            Assert.Null(BppGameAuthBridge.TryRead());

            var (session, _, setToken) = CreateStagingSession(runtime, sessionType);
            serviceMap[sessionType] = session;

            setToken(null);
            Assert.Null(BppGameAuthBridge.TryRead());

            setToken("   ");
            Assert.Null(BppGameAuthBridge.TryRead());

            setToken("  sdk.jwt.token.value  ");
            var snapshot = BppGameAuthBridge.TryRead();
            Assert.NotNull(snapshot);
            Assert.True(snapshot!.IsSdk);
            Assert.Equal(BppGameAuthProvider.Sdk, snapshot.AuthProvider);
            Assert.Equal("sdk.jwt.token.value", snapshot.AccessToken);
            Assert.Equal(string.Empty, snapshot.Platform);
            Assert.Equal(string.Empty, snapshot.Flavor);
        }
        finally
        {
            if (hadExisting && existing != null)
                serviceMap[sessionType] = existing;
            else
                serviceMap.Remove(sessionType);
        }
    }

    private static (
        object Session,
        Action<long?> SetAccountId,
        Action<string?> SetAccessToken
    ) CreateStagingSession(Assembly runtime, Type sessionType)
    {
        var sdkAssembly = Assembly.Load("Bazaar.Sdk");
        var sdkType = sdkAssembly.GetType("Bazaar.BazaarSdk", throwOnError: true)!;
        var sdk = RuntimeHelpers.GetUninitializedObject(sdkType);

        var accountField = sdkType.GetField(
            "_account",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        var account = Activator.CreateInstance(accountField.FieldType, nonPublic: true)!;
        accountField.SetValue(sdk, account);
        var accountIdProp = account
            .GetType()
            .GetProperty(
                "Id",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            )!;

        var tokenStoreField = sdkType.GetField(
            "_tokenStore",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        var tokenStore = RuntimeHelpers.GetUninitializedObject(tokenStoreField.FieldType);
        tokenStoreField.SetValue(sdk, tokenStore);
        var tokenBackingField = tokenStoreField.FieldType.GetField(
            "<Token>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        var accessTokenType = tokenBackingField.FieldType;

        var session = RuntimeHelpers.GetUninitializedObject(sessionType);
        sessionType
            .GetField("_sdk", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(session, sdk);

        return (
            session,
            id => accountIdProp.SetValue(account, id),
            rawToken =>
            {
                var boxed =
                    rawToken == null
                        ? null
                        : Activator.CreateInstance(
                            accessTokenType,
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                            binder: null,
                            [rawToken],
                            culture: null
                        );
                tokenBackingField.SetValue(tokenStore, boxed);
            }
        );
    }
}
