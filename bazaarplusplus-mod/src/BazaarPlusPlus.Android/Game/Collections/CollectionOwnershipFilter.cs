#nullable enable
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Localization;
using Il2CppTheBazaar;
using Il2CppTheBazaar.Extensions;
using Il2CppTheBazaar.UI;
using UnityEngine;
using UnityEngine.Events;
using Mode = BazaarPlusPlus.Core.Ui.CollectionOwnershipFilterMode;
using Object = UnityEngine.Object;
using Rules = BazaarPlusPlus.Core.Ui.CollectionOwnershipFilterRules;
using SaleItems = Il2CppSystem.Collections.Generic.IReadOnlyList<Il2Cpp.BazaarSaleItem>;
using SaleList = Il2CppSystem.Collections.Generic.List<Il2Cpp.BazaarSaleItem>;

namespace BazaarPlusPlus.Android.Game.Collections;

internal sealed class CollectionOwnershipFilter
{
    private CollectionUIController? _owner;
    private TMP_Dropdown? _dropdown;
    private TMP_Text? _count;
    private RectTransform? _rect;

    private Mode Selection => (Mode)_dropdown!.value;

    private static bool Alive([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] Object? obj) =>
        obj is not null && !obj.WasCollected && obj != null;

    // SetupShelfData receives the temporary list after the game's hero filter. Keep the
    // original available until the game has decided which shelves are navigable.
    internal SaleItems? Filter(CollectionsScreenController screen, ref SaleItems items)
    {
        if (
            !Alive(_owner)
            || !Alive(_dropdown)
            || !Alive(screen)
            || _owner.collectionsController != screen
            || Selection == Mode.All
        )
            return null;

        var original = items;
        var mode = Selection;
        // BazaarSaleItem is a boxed struct. Copy the native list and remove by index
        // so no proxy is passed as a generic value argument to IL2CPP.
        var source = items.Cast<SaleList>();
        var filtered = source.GetRange(0, source.Count);
        // Native ordering groups offers together. Remove each run in one shift.
        var end = filtered.Count;
        for (var i = end - 1; i >= 0; i--)
        {
            if (!Rules.Matches(filtered[i].Cost, mode))
                continue;
            if (end > i + 1)
                filtered.RemoveRange(i + 1, end - i - 1);
            end = i;
        }
        if (end > 0)
            filtered.RemoveRange(0, end);
        items = filtered.Cast<SaleItems>();
        return original;
    }

    internal void CheckShelves(CollectionsScreenController screen, SaleItems original)
    {
        var mode = Rules.ResolveMode(Selection, _owner!.GetFirstActiveCollectionIndex() >= 0);
        if (mode == Selection)
            return;

        // Reset first so the retry passes straight through, before RefreshCollections
        // checks for an empty collection. A genuinely empty catalog stays native.
        _dropdown!.SetValueWithoutNotify((int)mode);
        screen.SetupShelfData(original);
    }

    internal void Refresh(CollectionUIController owner)
    {
        if (!Alive(owner) || owner._currentCollectionIndex < 0)
            return;
        if (!Alive(_owner) || _owner != owner || !Alive(_count) || !Alive(_dropdown))
        {
            Reset();
            Attach(owner);
        }
        var type = owner.collectionIcons.IconPairs[owner._currentCollectionIndex].collectionType;
        var hero = AndroidGameIds.Optional(AndroidGameIds.Unboxed(() => owner.FilterHero));
        var items = owner._allItems;
        IEnumerable<int> Costs()
        {
            var length = items.Count;
            for (var i = 0; i < length; i++)
            {
                var item = items[i];
                if (item.CollectionType == type && CollectionManager.FitsHero(item, hero))
                    yield return item.Cost;
            }
        }
        var counts = Rules.Count(Costs());
        _count!.text = Rules
            .CountForMode(counts, Selection)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        Layout();
    }

    private void Attach(CollectionUIController owner)
    {
        _owner = owner;
        var hero = owner.heroFilter;
        var dropdown = _dropdown = Object.Instantiate(hero, hero.transform.parent);
        dropdown.name = "BPP_CollectionOwnershipFilter";
        _rect = dropdown.GetComponent<RectTransform>();
        dropdown.onValueChanged = new TMP_Dropdown.DropdownEvent();
        dropdown.ClearOptions();
        Localize();
        dropdown.SetValueWithoutNotify((int)Mode.All);
        if (Alive(dropdown.captionImage))
            dropdown.captionImage.enabled = false;
        AlignWithoutIcon(dropdown.captionText);
        AlignWithoutIcon(dropdown.itemText);
        _count = CloneCount(owner.heroFilterCount, hero.transform, dropdown.transform);
        dropdown.onValueChanged.AddListener((UnityAction<int>)new Action<int>(Changed));
    }

    private static void AlignWithoutIcon(TMP_Text? text)
    {
        if (!Alive(text))
            return;
        var rect = text.rectTransform;
        rect.offsetMin = new Vector2(44f, rect.offsetMin.y);
    }

    private static TMP_Text CloneCount(TMP_Text count, Transform source, Transform clone)
    {
        if (count.transform.IsChildOf(source))
        {
            var path = new Stack<int>();
            for (var part = count.transform; part != source; part = part.parent)
                path.Push(part.GetSiblingIndex());
            foreach (var index in path)
                clone = clone.GetChild(index);
            return clone.GetComponent<TMP_Text>();
        }

        var label = Object.Instantiate(count, clone);
        var rect = label.rectTransform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0.5f);
        rect.anchoredPosition = new Vector2(-44f, 0f);
        label.gameObject.SetActive(true);
        return label;
    }

    // Native navigation is explicit and gets rebuilt whenever available tabs change.
    internal void ConfigureNavigation(CollectionUIController owner)
    {
        if (
            !Alive(_owner)
            || _owner != owner
            || !Alive(_dropdown)
            || !_dropdown.isActiveAndEnabled
            || owner._gridSelection == null
            || owner._inspectionOpen
        )
            return;

        var hero = owner.heroFilter;
        if (hero.gameObject.activeSelf)
        {
            var nav = hero.navigation;
            _dropdown.SetNavigation(down: nav.selectOnDown, left: hero, right: nav.selectOnRight);
            nav.selectOnRight = _dropdown;
            hero.navigation = nav;
            return;
        }

        foreach (var tab in owner._navigationButtons)
        {
            if (!Alive(tab) || !tab.isActiveAndEnabled || !tab.interactable)
                continue;
            var nav = tab.navigation;
            _dropdown.SetNavigation(down: tab, right: nav.selectOnRight);
            nav.selectOnUp = _dropdown;
            tab.navigation = nav;
            break;
        }
    }

    private void Changed(int index)
    {
        if (Alive(_owner))
            _ = _owner.RefreshCollections(refetch: false);
    }

    internal void Localize()
    {
        if (!Alive(_owner) || !Alive(_dropdown))
            return;
        var options = _dropdown.options;
        for (var i = 0; i <= (int)Mode.Owned; i++)
        {
            var label = L.Resolve(CollectionOwnershipFilterText.Label((Mode)i));
            if (i < options.Count)
                options[i].text = label;
            else
                options.Add(new TMP_Dropdown.OptionData(label));
        }
        _dropdown.RefreshShownValue();
    }

    internal void Layout()
    {
        if (!Alive(_owner) || !Alive(_rect))
            return;
        var hero = _owner._heroFilterRect;
        var gems = _owner.rightAnchor;
        var screen = _owner.collectionsController;
        if (!Alive(hero) || !Alive(gems) || !Alive(screen) || !Alive(screen.Details))
        {
            _rect.gameObject.SetActive(false);
            return;
        }
        var edge = gems.TransformPoint(new Vector3(gems.rect.xMin, 0f, 0f));
        var (offset, scale, belowHero) = Rules.Placement(
            hero.gameObject.activeSelf,
            hero.rect.width,
            hero.pivot.x,
            hero.InverseTransformPoint(edge).x
        );
        var vertical = belowHero ? -(hero.rect.height + 22f) * hero.localScale.y : 0f;
        _rect.anchoredPosition =
            hero.anchoredPosition + new Vector2(offset * hero.localScale.x, vertical);
        var visible = scale > 0 && !screen.DetailsOpened;
        if (visible)
            _rect.localScale = hero.localScale * scale;
        if (_rect.gameObject.activeSelf == visible)
            return;
        _rect.gameObject.SetActive(visible);
        // Let the game restore its explicit links before adding a visible selector.
        if (_owner._gridSelection != null && !_owner._inspectionOpen)
            _owner.ConfigureCollectionNavigation();
    }

    internal void Reset(CollectionUIController? owner = null)
    {
        if (owner is not null && Alive(_owner) && _owner != owner)
            return;
        if (Alive(_dropdown))
            Object.Destroy(_dropdown.gameObject);
        _owner = null;
        _dropdown = null;
        _rect = null;
        _count = null;
    }
}
