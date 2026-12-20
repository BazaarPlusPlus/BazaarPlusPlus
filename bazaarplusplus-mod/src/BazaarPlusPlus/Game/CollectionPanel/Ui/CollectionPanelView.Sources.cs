#nullable enable
using BazaarPlusPlus.Infrastructure.UiTokens;
using UnityEngine.UIElements;

namespace BazaarPlusPlus.Game.CollectionPanel.Ui;

internal sealed partial class CollectionPanelView
{
    private void EnsureSourceChips(IReadOnlyList<CollectionSourceOptionViewModel> sources)
    {
        if (_sourceChipRow == null)
            return;
        if (SourceChipsMatch(sources))
            return;

        ClearSourceChipRow();
        VisualElement? sourceLine = null;
        for (var i = 0; i < sources.Count; i++)
        {
            if (i % Sizes.SourceChipsPerRow == 0)
            {
                sourceLine = CreateSourceChipLine();
                if (i > 0)
                    sourceLine.style.marginTop = UiSpacing.Xs;
                _sourceChipRow.Add(sourceLine);
            }

            var source = sources[i];
            var chip = CreateSourceChip(
                source,
                () => _commands.ToggleSource(source.SourceKey),
                out var icon
            );
            chip.tooltip = SourceTooltip(source);
            chip.style.marginRight =
                i % Sizes.SourceChipsPerRow == Sizes.SourceChipsPerRow - 1 ? 0f : UiSpacing.Sm;
            _sourceChips[source.SourceKey] = chip;
            _sourceChipIcons[source.SourceKey] = icon;
            _sourceOptions.Add(source);
            sourceLine!.Add(chip);
        }
    }

    private bool SourceChipsMatch(IReadOnlyList<CollectionSourceOptionViewModel> sources)
    {
        if (_sourceOptions.Count != sources.Count)
            return false;
        for (var i = 0; i < sources.Count; i++)
        {
            if (
                !string.Equals(
                    _sourceOptions[i].SourceKey,
                    sources[i].SourceKey,
                    StringComparison.Ordinal
                )
            )
                return false;
        }
        return true;
    }

    private void ClearSourceChipRow()
    {
        foreach (var button in _sourceChips.Values)
        {
            if (button.parent != null)
                button.parent.Remove(button);
        }

        _sourceChips.Clear();
        _sourceChipIcons.Clear();
        _sourceOptions.Clear();
        _sourceChipRow?.Clear();
    }

    private void RefreshSourceCells()
    {
        foreach (var source in _sourceOptions)
        {
            if (!_sourceChips.TryGetValue(source.SourceKey, out var chip))
                continue;

            var selected = string.Equals(
                source.SourceKey,
                _selectedSourceKey,
                StringComparison.Ordinal
            );
            _sourceChipIcons.TryGetValue(source.SourceKey, out var icon);
            RefreshSourceChip(chip, selected);
            RefreshSourceSelectionRing(chip, selected);
            if (icon != null)
                RefreshSourceEncounterHighlight(
                    icon,
                    _encounteredSourceKeys.Contains(source.SourceKey) && !selected
                );
            chip.SetEnabled(_sourceSelectorEnabled);
            chip.style.opacity = _sourceSelectorEnabled ? 1f : 0.58f;
        }
    }

    private Button CreateSourceChip(
        CollectionSourceOptionViewModel source,
        Action onClick,
        out VisualElement icon
    )
    {
        var chip = CreateButton(
            string.Empty,
            onClick,
            CurrentSourceChipBox(),
            CurrentSourceChipBox(),
            fixedWidth: false
        );
        chip.style.flexDirection = FlexDirection.Row;
        chip.style.justifyContent = Justify.Center;
        chip.style.alignItems = Align.Center;
        chip.style.marginRight = UiSpacing.Sm;
        chip.style.marginBottom = UiSpacing.Xs;
        StyleCollectionChip(chip, InGameTheme.NeutralChip, InGameTheme.NeutralInk);
        UiStyle.Radius(chip.style, Radii.CollectionPortraitChip);

        icon = CreateSourceChipIcon(source.DisplayName);
        chip.Add(icon);
        chip.Add(CreateSourceSelectionRing());
        ResizeSourceChip(chip, icon, CurrentSourceChipBox());
        LoadSourceChipIcon(source.SourceKey, source.RepresentativeTemplateId, icon);
        return chip;
    }

    private static string SourceTooltip(CollectionSourceOptionViewModel source) =>
        string.IsNullOrWhiteSpace(source.Description)
            ? source.DisplayName
            : $"{source.DisplayName} - {source.Description}";
}
