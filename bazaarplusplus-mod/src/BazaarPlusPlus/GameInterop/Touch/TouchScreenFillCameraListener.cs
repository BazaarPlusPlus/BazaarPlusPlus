#nullable enable
using BazaarPlusPlus.Mobile.NativeAdjustment;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.Events;

namespace BazaarPlusPlus.GameInterop.Touch;

/// <summary>
/// Subscribes to <see cref="CinemachineCore.CameraUpdatedEvent"/> so <see cref="TouchScreenFill"/>
/// adjusts the primary output camera after Cinemachine pushes its state, avoiding a Harmony patch
/// on <c>CinemachineBrain.LateUpdate</c> (which forces the brain into the Mono interpreter on iOS
/// and cannot react dynamically to fold/unfold aspect changes).
/// </summary>
internal sealed class TouchScreenFillCameraListener : IDisposable
{
    private readonly TouchScreenFill _screenFill;
    private readonly UnityAction<CinemachineBrain> _handler;
    private bool _disposed;

    public TouchScreenFillCameraListener(TouchScreenFill screenFill)
    {
        _screenFill = screenFill ?? throw new ArgumentNullException(nameof(screenFill));
        _handler = OnCameraUpdated;
        CinemachineCore.CameraUpdatedEvent?.AddListener(_handler);
    }

    internal static bool ShouldHandleCamera(object? outputCamera, object? mainCamera) =>
        outputCamera is not null
        && (mainCamera is null || ReferenceEquals(outputCamera, mainCamera));

    private void OnCameraUpdated(CinemachineBrain brain)
    {
        if (_disposed || brain == null || !brain.isActiveAndEnabled)
            return;
        var output = brain.OutputCamera;
        if (output == null)
            return;
        var main = Camera.main;
        if (!ShouldHandleCamera(output, main != null ? main : null))
            return;
        _screenFill.AfterCameraUpdate(output);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        CinemachineCore.CameraUpdatedEvent?.RemoveListener(_handler);
    }
}
