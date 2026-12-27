#nullable enable
using System.Collections;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace BazaarPlusPlus.GameInterop.Touch;

/// <summary>
/// Legacy fallback for builds where Mac compiled out <c>CardController.OnPointerDown</c>,
/// <c>OnPointerUp</c> and <c>HoldToLockRoutine</c> (ADR-0024, pre-1.0.13628). Starting in
/// 1.0.13628/1.0.13639, the Mac build includes the full native mobile card-press pipeline gated by
/// <c>ApplicationUtils.IsMobilePlatform()</c>, so <see cref="HasNativeMobilePress()"/> disables
/// this shim to avoid double-invoking <c>MainPointerUp</c>.
/// </summary>
internal static class TouchCardPress
{
    private const System.Reflection.BindingFlags InstanceMethods =
        System.Reflection.BindingFlags.Instance
        | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Public;

    private static long _holdLocks;

    public static bool HasNativeMobilePress() => HasNativeMobilePress(typeof(CardController));

    internal static bool HasNativeMobilePress(Type cardControllerType)
    {
        if (cardControllerType.GetMethod("AlternativePointerUp", InstanceMethods) != null)
            return true;

        var onPointerUp = cardControllerType.GetMethod("OnPointerUp", InstanceMethods);
        var il = onPointerUp?.GetMethodBody()?.GetILAsByteArray();
        return il is { Length: > 2 };
    }

    public static void Down(CardController card, PointerEventData eventData)
    {
        card._pressPos = eventData.position;
        card._pressTime = Time.unscaledTime;
        card._movedSincePress = false;
        card._holdLockTriggered = false;
        StopHold(card);
        if (card.isActiveAndEnabled)
            card._holdLockRoutine = card.StartCoroutine(Hold(card));
    }

    public static void Up(CardController card, PointerEventData eventData)
    {
        StopHold(card);
        card.MainPointerUp(eventData);
    }

    /// <summary>A drag began: the press is a move, not a hold or a tap.</summary>
    public static void Moved(CardController card)
    {
        card._movedSincePress = true;
        StopHold(card);
    }

    private static void StopHold(CardController card)
    {
        if (card._holdLockRoutine == null)
            return;
        card.StopCoroutine(card._holdLockRoutine);
        card._holdLockRoutine = null;
    }

    private static IEnumerator Hold(CardController card)
    {
        var threshold = EventSystem.current != null ? EventSystem.current.pixelDragThreshold : 10;
        while (Time.unscaledTime - card._pressTime < card.holdToLockSeconds)
        {
            var pointer = Pointer.current;
            if (pointer == null || !pointer.press.isPressed)
                yield break;
            if (
                (pointer.position.ReadValue() - card._pressPos).sqrMagnitude
                > threshold * threshold
            )
            {
                card._movedSincePress = true;
                yield break;
            }
            yield return null;
        }
        card._holdLockRoutine = null;
        card._holdLockTriggered = true;
        var tooltips = TheBazaar.Data.TooltipParentComponent;
        var controller = tooltips?.GetCardTooltipController(card.CardData);
        if (controller == null || controller.CurrentCard == null)
        {
            card.Select();
            controller = tooltips?.GetCardTooltipController(card.CardData);
        }
        if (controller == null || controller.IsLocked)
            yield break;
        controller.LockTooltipToggle();
        _holdLocks++;
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Touch, "touch.card_press.hold_locked"),
            ("locked", controller.IsLocked),
            ("hold_locks", _holdLocks)
        );
    }
}
