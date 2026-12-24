#nullable enable
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Localization;
using TheBazaar;
using TheBazaar.Extensions;
using TheBazaar.UI;
using UnityEngine;
using CollectionScreen = TheBazaar.UI.CollectionsScreenController;
using Mode = BazaarPlusPlus.Core.Ui.CollectionOwnershipFilterMode;
using Object = UnityEngine.Object;
using Rules = BazaarPlusPlus.Core.Ui.CollectionOwnershipFilterRules;
using SaleItems = System.Collections.Generic.IReadOnlyList<BazaarSaleItem>;

namespace BazaarPlusPlus.Game.Collections;

internal sealed class CollectionOwnershipFilter
{
    private CollectionUIController? _owner;
    private TMP_Dropdown? _dropdown;
    private TMP_Text? _count;
    private RectTransform? _rect;

    private LayoutDriver? _driver;

    private sealed class LayoutDriver : MonoBehaviour
    {
        internal CollectionOwnershipFilter? Filter;

        private void LateUpdate() => Filter?.Layout();
    }

    private Mode Selection => (Mode)_dropdown!.value;

    // SetupShelfData receives the temporary list after the game's hero filter. Keep the
    // original available until the game has decided which shelves are navigable.
    internal SaleItems? Filter(CollectionScreen screen, ref SaleItems items)
    {
        if (
            _owner == null
            || _dropdown == null
            || _owner.collectionsController != screen
            || Selection == Mode.All
        )
            return null;

        var original = items;
        var mode = Selection;
        items = items.Where(item => Rules.Matches(item.Cost, mode)).ToList();
        return original;
    }

    internal void CheckShelves(CollectionScreen screen, SaleItems original)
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
        if (owner._currentCollectionIndex < 0)
            return;
        if (_owner != owner)
        {
            Reset();
            Attach(owner);
        }
        var type = owner.collectionIcons.IconPairs[owner._currentCollectionIndex].collectionType;
        var hero = owner.FilterHero;
        var counts = Rules.Count(
            owner
                ._allItems.Where(item =>
                    item.CollectionType == type && CollectionManager.FitsHero(item, hero)
                )
                .Select(item => item.Cost)
        );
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
        if (dropdown.captionImage != null)
            dropdown.captionImage.enabled = false;
        AlignWithoutIcon(dropdown.captionText);
        AlignWithoutIcon(dropdown.itemText);
        _count = CloneCount(owner.heroFilterCount, hero.transform, dropdown.transform);
        dropdown.onValueChanged.AddListener(Changed);
        _driver = owner.gameObject.AddComponent<LayoutDriver>();
        _driver.Filter = this;
    }

    private static void AlignWithoutIcon(TMP_Text? text)
    {
        if (text == null)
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
            _owner != owner
            || _dropdown == null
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
            if (tab == null || !tab.isActiveAndEnabled || !tab.interactable)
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
        if (_owner != null)
            _ = _owner.RefreshCollections(refetch: false);
    }

    internal void Localize()
    {
        if (_dropdown == null)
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

    private void Layout()
    {
        if (_owner == null || _rect == null)
            return;
        var hero = _owner._heroFilterRect;
        var gems = _owner.rightAnchor;
        var screen = _owner.collectionsController;
        if (hero == null || gems == null || screen == null || screen.Details == null)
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
        if (owner is not null && _owner != owner)
            return;
        if (_driver != null)
            Object.Destroy(_driver);
        _driver = null;
        if (_dropdown != null)
            Object.Destroy(_dropdown.gameObject);
        _owner = null;
        _dropdown = null;
        _rect = null;
        _count = null;
    }
}
