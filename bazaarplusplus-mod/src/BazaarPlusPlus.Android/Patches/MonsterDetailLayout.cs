#nullable enable
using BazaarPlusPlus.Core.Mobile.Previews;
using BazaarPlusPlus.Mobile.Previews;
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.Patches;

internal static class MonsterDetailLayout
{
    private static RectTransform? _content;
    private static MonsterBoardShift _shift;
    private static float _lastDockedAt;
    private static int _errorReports;

    internal static bool HasChanges => _shift.Active;

    internal static bool CoversClock() =>
        TooltipPositionPatch.AnyDockedLeft() && VisibleBoard() != null;

    private static CardTooltipController? VisibleBoard()
    {
        var host = Il2CppTheBazaar.Data.TooltipParentComponent;
        if (host == null)
            return null;
        var primary = host.CardTooltipController;
        if (Visible(primary))
            return primary;
        var secondary = host.SecondaryCardTooltipController;
        return Visible(secondary) ? secondary : null;

        static bool Visible(CardTooltipController? controller)
        {
            var board = controller != null ? controller._monsterBoardTooltip : null;
            return board != null && board.gameObject.activeInHierarchy;
        }
    }

    public static void Tick()
    {
        try
        {
            var now = Time.unscaledTime;
            var owner = VisibleBoard();
            if (owner == null || !FindDockedLeft(out var right))
            {
                if (
                    MonsterBoardLayout.ShouldRestore(
                        _content != null && _content.gameObject.activeInHierarchy,
                        now - _lastDockedAt
                    )
                )
                    RestoreAll();
                return;
            }

            _lastDockedAt = now;
            ApplyBoard(owner, right);
        }
        catch (Exception exception)
        {
            if (System.Threading.Interlocked.Increment(ref _errorReports) <= 5)
                AndroidPatchHost.ReportProbeError("monster_detail_layout", exception);
        }
    }

    // The skill column and the board need not have the same owner. Measure the
    // outer dock, not the scrolled controller content or the full-screen board.
    private static bool FindDockedLeft(out float right)
    {
        right = 0;
        foreach (var controller in TooltipSceneRegistry.Controllers())
            if (TooltipPositionPatch.TryLeftColumn(controller, out var edge))
                right = Mathf.Max(right, edge);
        return right > 0;
    }

    private static void ApplyBoard(CardTooltipController owner, float columnRight)
    {
        var board = owner._monsterBoardTooltip;
        var root = board.transform;
        if (_content == null || !_content.IsChildOf(root))
        {
            RestoreAll();
            var node = root.TryCast<RectTransform>();
            if (node == null)
                return;
            _content = TooltipSceneRegistry.FindNamed(node, "MainSize");
        }
        var content = _content;
        if (content == null || !content.gameObject.activeInHierarchy)
            return;

        var canvas = TooltipPositionPatch.CanvasOf(content);
        var min = float.PositiveInfinity;
        var max = float.NegativeInfinity;
        // Only descendants move with MainSize. A fixed header or a full-screen
        // ancestor would feed the same error back into the next frame.
        void Include(Transform? child)
        {
            if (
                child == null
                || !child.gameObject.activeInHierarchy
                || !child.IsChildOf(content)
                || !TooltipPositionPatch.TryScreenRect(child, canvas, out var rect)
                || !(rect.width > 0 && float.IsFinite(rect.xMin) && float.IsFinite(rect.xMax))
            )
                return;
            min = Mathf.Min(min, rect.xMin);
            max = Mathf.Max(max, rect.xMax);
        }

        var count = content.childCount;
        for (var index = 0; index < count; index++)
            Include(content.GetChild(index));
        Include(board._carpetImage?.rectTransform);
        Include(board._healthText?.rectTransform);
        Include(owner.headerParent?.transform);
        Include(owner.monsterRewardTooltip?.parent?.transform);
        Include(owner.monsterRewardTooltip?.rewardsParent?.transform);
        Include(board._skillParent);
        if (board._sockets is { } sockets)
            foreach (var socket in sockets)
                Include(socket);
        // The native layout positions skills by hand, so they can extend
        // beyond their parent. Multi-slot items can also overhang a socket.
        if (board._activeSkills is { } skills)
            foreach (var skill in skills)
                Include(skill?.ParentRect);
        if (board._activeCards is { } cards)
            foreach (var card in cards)
                Include(card?.ParentRect);

        var pixels = MonsterBoardLayout.Offset(Screen.width, columnRight, min, max);
        if (
            Mathf.Abs(pixels) < 0.5f
            || content.parent == null
            || content.parent.GetComponent<LayoutGroup>() != null
            || !TooltipPositionPatch.TryScreenDeltaToLocal(
                content,
                canvas,
                pixels,
                0f,
                out var delta
            )
        )
            return;
        var position = content.localPosition;
        var nextX = position.x + delta.x;
        if (!float.IsFinite(nextX))
            return;
        var shift = _shift.Move(position.x, nextX);
        position.x = nextX;
        content.localPosition = position;
        _shift = shift;
    }

    public static void RestoreAll()
    {
        var node = _content;
        var shift = _shift;
        _content = null;
        _shift = default;
        if (node == null || !shift.Active)
            return;
        var current = node.localPosition;
        if (!shift.Owns(current.x))
            return;
        current.x = shift.HomeX;
        node.localPosition = current;
    }

    internal static void Reset()
    {
        RestoreAll();
        _lastDockedAt = 0;
    }
}
