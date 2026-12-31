#nullable enable
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.ModApi;
using BazaarPlusPlus.Storage.Sqlite;
using UnityEngine;

namespace BazaarPlusPlus.Game.Upload;

internal sealed class BackgroundUploadPump : MonoBehaviour
{
    private UploadPump? _pump;

    public void Initialize(
        IBppServices services,
        Func<string?> readEnvironmentIntegrityHeader,
        IClientAttestationSigner? signer = null
    )
    {
        _pump = UploadPump.Start(
            services,
            HostPlatformKey.Current,
            Time.unscaledTime,
            SqliteOpenOptions.Default,
            readEnvironmentIntegrityHeader: readEnvironmentIntegrityHeader,
            attestationSigner: signer,
            readUploadAuth: () =>
                UploadAuthSnapshot.Create(
                    BppClientCacheBridge.TryGetProfileAccountId(),
                    BppGameAuthBridge.TryRead()
                )
        );
    }

    private void Update() =>
        _pump?.Tick(Time.unscaledTime, deferBackground: MobilePowerSignals.DeferUploads);

    private void OnDestroy()
    {
        _pump?.Dispose();
        _pump = null;
    }
}
