#nullable enable
using System.Runtime.CompilerServices;
using BazaarPlusPlus.GameInterop.NativeSkin;
using BazaarPlusPlus.Mobile.Ui;
using TheBazaar.UI;
using TheBazaar.UI.Menu;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Game.HistoryPanel;

internal sealed class HistoryPanelMenuEntry : IDisposable
{
    private readonly ConditionalWeakTable<PooledScrollRectBase, RowPitch> _pitches = new();
    private Sprite? _icon;
    private NavigationMenuController? _menu;
    private SceneSelectOptionContainer? _historyRow;
    private string _unreadBadgeText = string.Empty;

    private sealed class RowPitch
    {
        internal float Spacing { get; init; }
        internal float ElementSize { get; init; }
    }

    private sealed class EntryData : PoolableUIData
    {
        internal Sprite? Icon { get; init; }
    }

    internal void SetUnreadBadge(string badgeText)
    {
        var normalized = badgeText ?? string.Empty;
        _unreadBadgeText = normalized;
        SyncMenuButtonBadge();
        SyncHistoryRowBadge();
    }

    internal void Append(NavigationMenuController menu, List<PoolableUIData> entries)
    {
        _menu = menu;
        SyncMenuButtonBadge();
        if (entries.Any(entry => entry is EntryData))
            return;
        var merchandiseIndex = entries.FindIndex(entry =>
            entry is TraversableScenesSO.TraversableScene scene
            && Uri.TryCreate(scene.OptionalLink, UriKind.Absolute, out var uri)
            && string.Equals(uri.Host, "shop.playthebazaar.com", StringComparison.OrdinalIgnoreCase)
        );
        entries.Insert(
            merchandiseIndex >= 0 ? merchandiseIndex + 1 : Math.Max(0, entries.Count - 1),
            new EntryData { Icon = LoadIcon() }
        );
    }

    // The extra row would overlap the MENU button. The pooler measures pitch only on its first Initialize, so reuse that baseline.
    internal void FitRows(PooledScrollRectBase pooler)
    {
        if (
            pooler.DataProvider is not NavigationMenuController menu
            || !pooler.ScrollRect.vertical
            || !pooler.ScrollRect.content.TryGetComponent<HorizontalOrVerticalLayoutGroup>(
                out var layout
            )
        )
            return;
        _menu = menu;
        SyncMenuButtonBadge();
        var original = _pitches.GetValue(
            pooler,
            _ => new RowPitch { Spacing = pooler._layoutSpacing, ElementSize = pooler.ElementSize }
        );
        var rows = menu._data.Count;
        var shrink =
            rows >= 2 && menu._data.Any(entry => entry is EntryData)
                ? original.ElementSize / (rows - 1)
                : 0f;
        layout.spacing = original.Spacing - shrink;
        pooler._layoutSpacing = original.Spacing - shrink;
        pooler.ElementSize = original.ElementSize - shrink;
    }

    private Sprite? LoadIcon()
    {
        if (_icon != null)
            return _icon;
        using var stream = typeof(HistoryPanelMenuEntry).Assembly.GetManifestResourceStream(
            "BazaarPlusPlus.Resources.HistoryPanel.history-menu.png"
        );
        if (stream == null)
            return null;
        _icon = DesktopNativeSkin.DecodeSprite(stream, mesh: SpriteMeshType.Tight);
        return _icon;
    }

    public void Dispose()
    {
        _unreadBadgeText = string.Empty;
        SyncMenuButtonBadge();
        SyncHistoryRowBadge();
        _menu = null;
        _historyRow = null;
        if (_icon == null)
            return;
        UnityEngine.Object.Destroy(_icon.texture);
        UnityEngine.Object.Destroy(_icon);
        _icon = null;
    }

    internal void Refresh(SceneSelectOptionContainer row)
    {
        if (row.Data is not EntryData entry)
        {
            if (ReferenceEquals(_historyRow, row))
                _historyRow = null;
            GhostUnreadBadgeUi.HideBadge(
                row._animationGroup != null ? row._animationGroup.transform : null
            );
            GhostUnreadBadgeUi.HideBadge(row.transform);
            return;
        }
        row._text.text = HistoryPanelText.Title();
        row.UpdateForTextSize(row._text);
        row._icon.sprite = entry.Icon;
        row._isSelected = false;
        row.HandleSelectedVisualState();
        row.gameObject.name = "BppHistoryMenuEntry";
        _historyRow = row;
        SyncHistoryRowBadge();
    }

    internal bool Select(SceneSelectOptionContainer row, bool selected)
    {
        if (row.Data is not EntryData)
            return true;
        if (selected && !TheBazaar.Data.IsInCombat)
        {
            row.OnSelected?.Invoke();
            row._toggle.SetIsOnWithoutNotify(false);
            HistoryPanel.OpenFromDockEntry();
        }
        return false;
    }

    private void SyncMenuButtonBadge()
    {
        if (_menu == null)
            return;
        var button = _menu._menuButton;
        if (button == null)
            return;
        var fallbackFont =
            _historyRow != null && _historyRow._text != null
                ? _historyRow._text.font
                : _menu.GetComponentInChildren<TMP_Text>(includeInactive: true)?.font;
        GhostUnreadBadgeUi.SyncMenuButtonBadge(
            button.transform,
            _unreadBadgeText,
            fallbackFont,
            ConfigureBadgeLabel
        );
    }

    private void SyncHistoryRowBadge()
    {
        if (_historyRow == null)
            return;
        if (_historyRow.Data is not EntryData)
        {
            _historyRow = null;
            return;
        }
        var target =
            _historyRow._animationGroup != null
                ? _historyRow._animationGroup.transform
                : _historyRow.transform;
        GhostUnreadBadgeUi.SyncMenuRowBadge(
            target,
            _unreadBadgeText,
            _historyRow._text != null ? _historyRow._text.font : null,
            ConfigureBadgeLabel
        );
    }

    private static void ConfigureBadgeLabel(TMP_Text label) =>
        label.textWrappingMode = TextWrappingModes.NoWrap;
}
