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
            _sourceChipOrder.Add(source.SourceKey);
            sourceLine!.Add(chip);
        }
    }

    private bool SourceChipsMatch(IReadOnlyList<CollectionSourceOptionViewModel> sources)
    {
        if (_sourceChipOrder.Count != sources.Count)
            return false;
        for (var i = 0; i < sources.Count; i++)
        {
            if (!string.Equals(_sourceChipOrder[i], sources[i].SourceKey, StringComparison.Ordinal))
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
        _sourceChipOrder.Clear();
        _sourceChipRow?.Clear();
    }

    private void RefreshSourceCells(
        string? selectedSourceKey,
        IReadOnlyCollection<string> encounteredSourceKeys,
        bool sourceSelectorEnabled
    )
    {
        foreach (var sourceKey in _sourceChipOrder)
        {
            if (!_sourceChips.TryGetValue(sourceKey, out var chip))
                continue;

            var selected = string.Equals(sourceKey, selectedSourceKey, StringComparison.Ordinal);
            _sourceChipIcons.TryGetValue(sourceKey, out var icon);
            RefreshSourceChip(chip, selected);
            RefreshSourceSelectionRing(chip, selected);
            if (icon != null)
                RefreshSourceEncounterHighlight(
                    icon,
                    encounteredSourceKeys.Contains(sourceKey) && !selected
                );
            chip.SetEnabled(sourceSelectorEnabled);
            chip.style.opacity = sourceSelectorEnabled ? 1f : 0.58f;
        }
    }

    private Button CreateSourceChip(
        CollectionSourceOptionViewModel source,
        Action onClick,
        out VisualElement icon
    )
    {
        var box = CurrentSourceChipBox();
        var chip = CreateButton(string.Empty, onClick, box, box, fixedWidth: false);
        chip.style.flexDirection = FlexDirection.Row;
        chip.style.justifyContent = Justify.Center;
        chip.style.alignItems = Align.Center;
        chip.style.marginBottom = UiSpacing.Xs;
        StyleCollectionChip(chip, InGameTheme.NeutralChip, InGameTheme.NeutralInk);
        UiStyle.Radius(chip.style, Radii.CollectionPortraitChip);

        icon = CreateSourceChipIcon(source.DisplayName);
        chip.Add(icon);
        chip.Add(CreateSourceSelectionRing());
        ResizeSourceChip(chip, icon, box);
        LoadSourceChipIcon(source.SourceKey, source.RepresentativeTemplateId, icon);
        return chip;
    }

    private static string SourceTooltip(CollectionSourceOptionViewModel source) =>
        string.IsNullOrWhiteSpace(source.Description)
            ? source.DisplayName
            : $"{source.DisplayName} - {source.Description}";
}
