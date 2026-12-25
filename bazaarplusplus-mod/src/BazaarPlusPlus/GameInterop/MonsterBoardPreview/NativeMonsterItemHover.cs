#nullable enable

using BazaarGameClient.Domain.Models.Cards;
using BazaarPlusPlus.Core.Cards.LiveCards;
using BazaarPlusPlus.GameInterop.LiveCards;
using TheBazaar;
using TheBazaar.Tooltips;
using TheBazaar.UI;
using TheBazaar.UI.Tooltips;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BazaarPlusPlus.GameInterop.MonsterBoardPreview;

internal readonly struct MonsterItemLookupRequest
{
    private readonly Action? _collapseTooltip;

    internal MonsterItemLookupRequest(LiveCardRead item, Action collapseTooltip)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        _collapseTooltip =
            collapseTooltip ?? throw new ArgumentNullException(nameof(collapseTooltip));
    }

    internal LiveCardRead Item { get; }

    internal void CollapseTooltip() => _collapseTooltip?.Invoke();
}

internal static class NativeMonsterItemHover
{
    internal static CardPreviewItem? Resolve(CardTooltipController? secondary)
    {
        if (secondary == null)
            return null;

        var primary = secondary.PrimaryTooltipController;
        if (
            primary == null
            || !primary.IsLocked
            || primary.CurrentTooltipData is not CardTooltipData { Monster: not null }
            || secondary.CurrentTooltipData
                is not CardTooltipData { CardInstance: ItemCard item } data
            || item.TemplateId == Guid.Empty
            || Data.Run?.Player == null
        )
            return null;

        var boardTooltip = primary._monsterBoardTooltip;
        if (boardTooltip == null || boardTooltip._activeCards is not { } activeCards)
            return null;

        // Pooled previews can share a template. OnHover passes the exact preview's data.
        foreach (var card in activeCards)
        {
            if (card != null && ReferenceEquals(card._tooltipData, data))
                return card;
        }

        return null;
    }

    internal static bool ShouldSuppressNativeToggle(CardTooltipController? controller)
    {
        if (controller == null || !TryResolveRightClicked(out var secondary, out _))
            return false;

        return controller == secondary || controller == secondary.PrimaryTooltipController;
    }

    internal static bool TryReadRightClickLookup(out MonsterItemLookupRequest request)
    {
        if (!TryResolveRightClicked(out var secondary, out var item))
        {
            request = default;
            return false;
        }

        var primary = secondary.PrimaryTooltipController;
        request = new MonsterItemLookupRequest(
            LiveCardSnapshotReader.Card(item, socket: null),
            () =>
            {
                if (primary != null)
                    primary.Unlock();
            }
        );
        return true;
    }

    private static bool TryResolveRightClicked(
        out CardTooltipController secondary,
        out ItemCard item
    )
    {
        secondary = null!;
        item = null!;

        var mouse = Mouse.current;
        if (mouse == null || !mouse.rightButton.wasReleasedThisFrame)
            return false;

        var parent = Data.TooltipParentComponent;
        var candidate = parent != null ? parent.SecondaryCardTooltipController : null;
        if (
            candidate == null
            || Resolve(candidate) is not { } card
            || card.ParentRect == null
            || candidate.CurrentTooltipData
                is not CardTooltipData { CardInstance: ItemCard cardItem }
        )
            return false;

        // A delayed tooltip or gamepad selection can outlive the pointer's stay on the card.
        var canvas = card._canvas;
        var camera =
            canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                ? canvas.worldCamera
                : null;
        if (
            !RectTransformUtility.RectangleContainsScreenPoint(
                card.ParentRect,
                mouse.position.ReadValue(),
                camera
            )
        )
            return false;

        secondary = candidate;
        item = cardItem;
        return true;
    }
}
