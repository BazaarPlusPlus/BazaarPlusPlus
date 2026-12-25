#nullable enable
using System.Reflection;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Mobile.Ui;
using HarmonyLib;
using TheBazaar.Localization;
using TheBazaar.UI.Components;
using TheBazaar.UIScripts;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Game.Settings;

internal sealed class BppNativeSettingsSectionController : MonoBehaviour
{
    private const string SectionObjectName = "BPP_SettingsSection";
    private const string NavigationObjectName = "BPP_SettingsNavigationToggle";
    private const string RowObjectPrefix = "BPP_SettingsRow_";
    private const string ToggleGroupSpacerObjectName = "BPP_SettingsToggleGroupSpacer";
    private const string TogglePairObjectPrefix = "BPP_SettingsTogglePair_";
    private const string TogglePairFillerObjectName = "BPP_SettingsTogglePairFiller";
    private const float ToggleColumnSpacing = 24f;
    private const float SplitContainerExtraHeight = 24f;
    private const float InactiveActionAlpha = 0.5f;

    private static readonly FieldInfo? EntriesField = AccessTools.Field(
        typeof(ScrollSpyController),
        "_entries"
    );
    private static readonly FieldInfo? ScrollRectField = AccessTools.Field(
        typeof(ScrollSpyController),
        "_scrollRect"
    );
    private static readonly FieldInfo? ContactSupportButtonField = AccessTools.Field(
        typeof(OptionsDialogController),
        "ContactSupportButton"
    );
    private static readonly FieldInfo? CloseButtonField = AccessTools.Field(
        typeof(OptionsDialogController),
        "CloseButton"
    );
    private static readonly FieldInfo? AnonymousToggleField = AccessTools.Field(
        typeof(OptionsDialogController),
        "_anonymousModeToggle"
    );
    private static readonly FieldInfo? ResolutionDropdownField = AccessTools.Field(
        typeof(OptionsDialogController),
        "ResolutionDropdown"
    );

    private readonly List<NativeRowView> _rows = [];
    private OptionsDialogController? _optionsDialog;
    private Button? _closeButton;
    private RectTransform? _sectionRoot;
    private RectTransform? _navigationRoot;
    private IReadOnlyList<BppSettingsRowState>? _lastStates;
    private float _nextStateProbeAt;
    private string? _screenKey;
    private float? _nativeSpacing;

    internal static void TryInstall(ScrollSpyController scrollSpy)
    {
        if (scrollSpy == null)
            return;

        if (EntriesField == null || ScrollRectField == null)
        {
            NativeSettingsLogState.ReportInstallFailure(
                SettingsNativeSectionStage.ResolveDialogFields,
                SettingsLogReasonCode.DialogFieldUnavailable,
                field: EntriesField == null ? "_entries" : "_scrollRect"
            );
            return;
        }

        var optionsDialog = scrollSpy.GetComponentInParent<OptionsDialogController>(
            TouchPlatform.IsMobile
        );
        if (optionsDialog == null)
            return;

        if (optionsDialog.GetComponent<BppNativeSettingsSectionController>() != null)
            return;

        RectTransform? stagedSection = null;
        RectTransform? stagedNavigation = null;
        ScrollSpyEntry[]? originalEntries = null;
        var footer = new FooterRollback();
        var entriesCommitted = false;
        var logAttempt = new NativeSettingsInstallLogAttempt();
        try
        {
            var entries = EntriesField.GetValue(scrollSpy) as ScrollSpyEntry[];
            var scrollRect = ScrollRectField.GetValue(scrollSpy) as ScrollRect;
            var contactButton = ContactSupportButtonField?.GetValue(optionsDialog) as Button;
            var closeButton = CloseButtonField?.GetValue(optionsDialog) as Button;
            var toggleDonor = AnonymousToggleField?.GetValue(optionsDialog) as Toggle;
            var choiceDonor = ResolutionDropdownField?.GetValue(optionsDialog) as TMP_Dropdown;
            if (TouchPlatform.IsMobile)
            {
                toggleDonor = TouchSettingsTargets.FirstActive(
                    optionsDialog._keywordLegend,
                    optionsDialog._socketEffectLegend,
                    optionsDialog._fastForwardFirstFight,
                    optionsDialog._hideOpponentNamesToggle,
                    toggleDonor
                );
                choiceDonor = TouchSettingsTargets.FirstActive(
                    choiceDonor,
                    optionsDialog._languageSetting
                );
            }
            if (
                entries == null
                || entries.Length == 0
                || scrollRect?.content == null
                || contactButton == null
                || closeButton == null
                || toggleDonor == null
                || choiceDonor == null
            )
            {
                NativeSettingsLogState.ReportInstallFailure(
                    SettingsNativeSectionStage.ResolveDialogFields,
                    SettingsLogReasonCode.DialogFieldUnavailable,
                    field: entries == null || entries.Length == 0 ? "_entries"
                        : scrollRect?.content == null ? "_scrollRect"
                        : contactButton == null ? "ContactSupportButton"
                        : closeButton == null ? "CloseButton"
                        : toggleDonor == null ? "_anonymousModeToggle"
                        : "ResolutionDropdown"
                );
                return;
            }
            originalEntries = entries;

            var supportSection = FindDirectChildAncestor(
                scrollRect.content,
                contactButton.transform
            );
            if (supportSection == null)
            {
                NativeSettingsLogState.ReportInstallFailure(
                    SettingsNativeSectionStage.ResolveSupportSection,
                    SettingsLogReasonCode.SupportSectionUnavailable
                );
                return;
            }

            var supportIndex = FindEntryIndex(entries, supportSection);
            if (supportIndex < 0 || entries[supportIndex].NavButtonRoot == null)
            {
                NativeSettingsLogState.ReportInstallFailure(
                    SettingsNativeSectionStage.ResolveScrollSpyEntry,
                    SettingsLogReasonCode.ScrollSpyEntryUnavailable
                );
                return;
            }

            var supportNavigation = entries[supportIndex].NavButtonRoot;
            stagedSection = CloneInactive(supportSection, supportSection.parent, SectionObjectName);
            stagedNavigation = CloneInactive(
                supportNavigation,
                supportNavigation.parent,
                NavigationObjectName
            );
            if (stagedSection == null || stagedNavigation == null)
                throw new InvalidOperationException("Failed to stage native settings clones.");

            ConfigureNavigation(stagedNavigation);
            var controller =
                optionsDialog.gameObject.AddComponent<BppNativeSettingsSectionController>();
            controller._optionsDialog = optionsDialog;
            controller._closeButton = closeButton;
            controller._sectionRoot = stagedSection;
            controller._navigationRoot = stagedNavigation;
            controller.BuildSection(
                stagedSection,
                scrollRect.content,
                contactButton,
                toggleDonor,
                choiceDonor
            );
            controller.HideNativeFooter(supportSection, logAttempt, footer);

            var expandedEntries = new ScrollSpyEntry[entries.Length + 1];
            Array.Copy(entries, 0, expandedEntries, 0, supportIndex + 1);
            expandedEntries[supportIndex + 1] = new ScrollSpyEntry
            {
                NavButtonRoot = stagedNavigation,
                SectionRoot = stagedSection,
            };
            Array.Copy(
                entries,
                supportIndex + 1,
                expandedEntries,
                supportIndex + 2,
                entries.Length - supportIndex - 1
            );

            stagedSection.SetSiblingIndex(supportSection.GetSiblingIndex() + 1);
            stagedNavigation.SetSiblingIndex(supportNavigation.GetSiblingIndex() + 1);
            EntriesField.SetValue(scrollSpy, expandedEntries);
            entriesCommitted = true;
            stagedSection.gameObject.SetActive(true);
            stagedNavigation.gameObject.SetActive(true);
            controller.RebuildLayout();
            controller.RefreshView(force: true);
            logAttempt.CommitSuccess();
            stagedSection = null;
            stagedNavigation = null;
        }
        catch (Exception ex)
        {
            if (entriesCommitted && originalEntries != null)
                EntriesField.SetValue(scrollSpy, originalEntries);
            footer.Undo();
            if (stagedSection != null)
                DestroyImmediate(stagedSection.gameObject);
            if (stagedNavigation != null)
                DestroyImmediate(stagedNavigation.gameObject);

            var controller = optionsDialog.GetComponent<BppNativeSettingsSectionController>();
            if (controller != null)
                DestroyImmediate(controller);
            NativeSettingsLogState.ReportInstallFailure(
                SettingsNativeSectionStage.Install,
                SettingsLogReasonCode.InstallException,
                ex
            );
        }
    }

    internal static void RefreshAll()
    {
        foreach (
            var controller in FindObjectsByType<BppNativeSettingsSectionController>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None
            )
        )
            controller.RefreshView(force: true);
    }

    private void OnEnable()
    {
        RebuildLayout();
        RefreshView(force: true);
    }

    private void Update()
    {
        if (Time.unscaledTime < _nextStateProbeAt)
            return;

        _nextStateProbeAt = Time.unscaledTime + 0.5f;
        RefreshView(force: false);
    }

    private void BuildSection(
        RectTransform sectionRoot,
        RectTransform content,
        Button actionDonor,
        Toggle toggleDonor,
        TMP_Dropdown choiceDonor
    )
    {
        StripNativeLocalization(sectionRoot);
        SetSectionHeader(sectionRoot);
        RemoveDonorRows(sectionRoot);
        RemoveDonorArtifacts(sectionRoot);

        foreach (
            var definition in BppSettingsSectionRules.BuildOrder(BppSettingsDockCatalog.Definitions)
        )
        {
            var sourceControl = definition.ControlKind switch
            {
                BppSettingsControlKind.Toggle => (Selectable)toggleDonor,
                BppSettingsControlKind.Choice => choiceDonor,
                _ => actionDonor,
            };
            var sourceSection = FindDirectChildAncestor(content, sourceControl.transform);
            if (sourceSection == null)
                throw new InvalidOperationException($"No source section for '{definition.Key}'.");

            var sourceRow = FindSingleSelectableRow(sourceSection, sourceControl);
            if (sourceRow == null)
                throw new InvalidOperationException($"No source row for '{definition.Key}'.");

            var rowObject = Instantiate(
                sourceRow.gameObject,
                sectionRoot,
                worldPositionStays: false
            );
            rowObject.name = RowObjectPrefix + definition.Key;
            rowObject.SetActive(true);
            StripNativeLocalization(rowObject.transform);
            var rowRect = rowObject.GetComponent<RectTransform>();
            if (rowRect == null)
                throw new InvalidOperationException(
                    $"Row '{definition.Key}' has no RectTransform."
                );

            var view = ConfigureRow(definition, rowRect);
            _rows.Add(view);
        }

        if (!TouchPlatform.IsMobile)
            GroupToggleRows(sectionRoot);
    }

    private NativeRowView ConfigureRow(BppSettingsDockDefinition definition, RectTransform rowRoot)
    {
        Toggle? toggle = null;
        TMP_Dropdown? choice = null;
        Button? action = null;
        switch (definition.ControlKind)
        {
            case BppSettingsControlKind.Toggle:
                toggle = rowRoot.GetComponentInChildren<Toggle>(true);
                if (toggle == null)
                    throw new InvalidOperationException(
                        $"Toggle donor failed for '{definition.Key}'."
                    );
                toggle.onValueChanged = new Toggle.ToggleEvent();
                toggle.onValueChanged.AddListener(enabled =>
                {
                    definition.WriteToggle?.Invoke(enabled);
                    RefreshView(force: true);
                });
                RemoveOtherSelectables(rowRoot, toggle);
                break;
            case BppSettingsControlKind.Choice:
                choice = rowRoot.GetComponentInChildren<TMP_Dropdown>(true);
                if (choice == null)
                    throw new InvalidOperationException(
                        $"Choice donor failed for '{definition.Key}'."
                    );
                choice.onValueChanged = new TMP_Dropdown.DropdownEvent();
                choice.onValueChanged.AddListener(selectedIndex =>
                {
                    var standard = BppSettingsSectionRules.StandardIndex(
                        definition.ResolveChoiceState?.Invoke(CurrentLanguageCode),
                        selectedIndex
                    );
                    if (standard is not { } standardIndex)
                        return;

                    definition.SelectStandardChoice?.Invoke(standardIndex);
                    RefreshView(force: true);
                });
                RemoveOtherSelectables(rowRoot, choice);
                if (TouchPlatform.IsMobile)
                {
                    ApplyChoiceFont(choice, rowRoot);
                    var caption = choice.captionText;
                    if (caption != null)
                    {
                        // Capture the donor's size once. A long selection must not shrink later ones.
                        caption.fontSizeMax = caption.fontSize;
                        caption.fontSizeMin = caption.fontSizeMax * 0.7f;
                        caption.enableAutoSizing = true;
                        caption.textWrappingMode = TextWrappingModes.NoWrap;
                    }
                }
                break;
            default:
                action = rowRoot.GetComponentInChildren<Button>(true);
                if (action == null)
                    throw new InvalidOperationException(
                        $"Action donor failed for '{definition.Key}'."
                    );
                action.onClick = new Button.ButtonClickedEvent();
                action.onClick.AddListener(() => ActivateAction(definition));
                RemoveOtherSelectables(rowRoot, action);
                break;
        }

        return new NativeRowView(definition, rowRoot, toggle, choice, action);
    }

    private void ActivateAction(BppSettingsDockDefinition definition)
    {
        var step = BppSettingsSectionRules.OnActionTap(definition);
        if (step == BppSettingsActionStep.Ignore)
            return;

        if (step == BppSettingsActionStep.CloseThenRun)
            _closeButton?.onClick.Invoke();

        definition.Activate?.Invoke();
        RefreshView(force: true);
    }

    private void RefreshView(bool force)
    {
        if (_rows.Count == 0)
            return;

        if (TouchPlatform.IsMobile && _screenKey != TouchScreen.Key())
            force = true;
        var languageCode = CurrentLanguageCode;
        var states = new BppSettingsRowState[_rows.Count];
        for (var index = 0; index < _rows.Count; index++)
            states[index] = BppSettingsSectionRules.Resolve(_rows[index].Definition, languageCode);

        if (!force && _lastStates != null && BppSettingsSectionRules.SameState(_lastStates, states))
            return;

        _lastStates = states;
        for (var index = 0; index < _rows.Count; index++)
        {
            var row = _rows[index];
            var state = states[index];
            row.Root.gameObject.SetActive(state.Visible);
            if (state.Visible)
                ApplyRow(row, state);
        }
        if (TouchPlatform.IsMobile)
            ApplyTouchTargets();
    }

    private void ApplyTouchTargets()
    {
        if (_sectionRoot == null)
            return;
        _screenKey = TouchScreen.Key();
        RebuildLayout();
        var canvas = _sectionRoot.GetComponentInParent<Canvas>(true)?.rootCanvas;
        var scale = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
        var group = _sectionRoot.GetComponent<VerticalLayoutGroup>();
        if (
            TouchSettingsTargets.FitSpacing(
                group,
                _rows.Select(row => row.Root),
                scale,
                ref _nativeSpacing
            )
        )
            RebuildLayout();

        foreach (var row in _rows)
        {
            if (!row.Root.gameObject.activeSelf)
                continue;
            if (row.Choice != null)
                row.Targets.FitOptions(row.Choice, scale);
            var control = (row.Toggle as Selectable) ?? (row.Choice as Selectable) ?? row.Action;
            if (control != null)
                TouchSettingsTargets.EnsureHitArea(control, row.Root, group?.spacing ?? 0f);
        }
    }

    private static void ApplyRow(NativeRowView row, BppSettingsRowState state)
    {
        SetRowLabel(row, state.Label);
        switch (state.Kind)
        {
            case BppSettingsControlKind.Toggle when row.Toggle != null:
                row.Toggle.SetIsOnWithoutNotify(state.ToggleOn);
                row.Toggle.interactable = state.Interactable;
                break;
            case BppSettingsControlKind.Choice when row.Choice != null && state.Resolved:
                if (TouchPlatform.IsMobile)
                    ApplyChoiceFont(row.Choice, row.Root);
                row.Choice.options.Clear();
                foreach (var option in state.Options)
                    row.Choice.options.Add(new TMP_Dropdown.OptionData(option));
                row.Choice.SetValueWithoutNotify(state.SelectedIndex);
                row.Choice.RefreshShownValue();
                row.Choice.interactable = state.Interactable;
                break;
            case BppSettingsControlKind.Action when row.Action != null:
            {
                row.Action.interactable = state.Interactable;
                // The donor button has no disabled sprite, so dim the row to show that it is unavailable.
                var group = row.Root.GetComponent<CanvasGroup>();
                if (group == null)
                    group = row.Root.gameObject.AddComponent<CanvasGroup>();
                group.alpha = state.Interactable ? 1f : InactiveActionAlpha;
                break;
            }
        }
    }

    private void HideNativeFooter(
        RectTransform supportSection,
        NativeSettingsInstallLogAttempt logAttempt,
        FooterRollback footer
    )
    {
        if (_optionsDialog == null)
            return;

        var dialogRoot = _optionsDialog.transform as RectTransform;
        var splitContainer =
            _optionsDialog.transform.Find("ScalerOffset/SplitContainer") as RectTransform;
        if (dialogRoot == null || splitContainer == null)
        {
            logAttempt.ObserveLayoutFailure(
                SettingsNativeLayoutOperation.FooterGeometry,
                SettingsLogReasonCode.GeometryUnavailable
            );
            return;
        }
        logAttempt.ObserveLayoutSuccess(
            SettingsNativeLayoutOperation.FooterGeometry,
            SettingsNativeLayoutOutcome.Applied,
            affectedCount: 1
        );

        var scalerOffset = splitContainer.parent;
        var footerLabel = scalerOffset?.Find("Notice_ChangeAuto")?.gameObject;
        var divider = scalerOffset?.Find("Divider_1")?.gameObject;
        if (footerLabel != null)
            footer.Hide(footerLabel);
        if (divider != null)
            footer.Hide(divider);

        var footerMutationCount = footer.HiddenCount;
        if (footerMutationCount == 0)
        {
            logAttempt.ObserveLayoutFailure(
                SettingsNativeLayoutOperation.FooterSiblings,
                SettingsLogReasonCode.GeometryUnavailable
            );
        }
        else
        {
            logAttempt.ObserveLayoutSuccess(
                SettingsNativeLayoutOperation.FooterSiblings,
                SettingsNativeLayoutOutcome.Applied,
                footerMutationCount
            );
        }

        var supportBuffer = supportSection.Find("Buffer")?.gameObject;
        if (supportBuffer != null)
        {
            footer.Hide(supportBuffer);
            logAttempt.ObserveLayoutSuccess(
                SettingsNativeLayoutOperation.SupportBottomBuffer,
                SettingsNativeLayoutOutcome.Applied,
                affectedCount: 1
            );
        }
        else
        {
            logAttempt.ObserveLayoutFailure(
                SettingsNativeLayoutOperation.SupportBottomBuffer,
                SettingsLogReasonCode.SupportBufferUnavailable
            );
        }

        var expansion = ExpandSplitContainer(splitContainer, footerLabel, divider, footer);
        logAttempt.ObserveLayoutSuccess(
            SettingsNativeLayoutOperation.SplitContainer,
            expansion.Applied
                ? SettingsNativeLayoutOutcome.Applied
                : SettingsNativeLayoutOutcome.Skipped,
            expansion.Applied ? 1 : 0,
            expansion.GrowthUnits
        );
        LayoutRebuilder.ForceRebuildLayoutImmediate(dialogRoot);
    }

    private static SplitContainerExpansion ExpandSplitContainer(
        RectTransform splitContainer,
        GameObject? footerLabel,
        GameObject? divider,
        FooterRollback footer
    )
    {
        if (splitContainer.parent is not RectTransform parent)
            return default;

        var targetBottomY = float.PositiveInfinity;
        foreach (var footerObject in new[] { footerLabel, divider })
        {
            if (footerObject?.transform is not RectTransform footerRect)
                continue;

            var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(
                parent,
                footerRect
            );
            targetBottomY = Math.Min(targetBottomY, bounds.min.y);
        }

        if (!float.IsFinite(targetBottomY))
            return default;

        var corners = new Vector3[4];
        splitContainer.GetWorldCorners(corners);
        var currentBottomY = parent.InverseTransformPoint(corners[0]).y;
        var releasedHeight = currentBottomY - targetBottomY;
        if (releasedHeight <= 0f)
            return default;

        var totalGrowth = releasedHeight + SplitContainerExtraHeight;
        var halfGrowth = totalGrowth * 0.5f;
        footer.RecordSplitContainer(splitContainer);
        splitContainer.offsetMin = new Vector2(
            splitContainer.offsetMin.x,
            splitContainer.offsetMin.y - halfGrowth
        );
        splitContainer.offsetMax = new Vector2(
            splitContainer.offsetMax.x,
            splitContainer.offsetMax.y + halfGrowth
        );
        splitContainer.anchoredPosition = new Vector2(splitContainer.anchoredPosition.x, 0f);
        return new SplitContainerExpansion(true, totalGrowth);
    }

    private readonly record struct SplitContainerExpansion(bool Applied, float GrowthUnits);

    private void RebuildLayout()
    {
        if (_sectionRoot == null)
            return;

        for (var current = _sectionRoot; current != null; current = current.parent as RectTransform)
            LayoutRebuilder.ForceRebuildLayoutImmediate(current);
    }

    private static void ConfigureNavigation(RectTransform navigationRoot)
    {
        StripNativeLocalization(navigationRoot);
        var toggle = navigationRoot.GetComponent<Toggle>();
        if (toggle == null)
            throw new InvalidOperationException(
                "Native support navigation donor was not a Toggle."
            );

        toggle.onValueChanged = new Toggle.ToggleEvent();
        toggle.SetIsOnWithoutNotify(false);
        foreach (var label in navigationRoot.GetComponentsInChildren<TextMeshProUGUI>(true))
        {
            label.fontStyle &= ~FontStyles.UpperCase;
            label.text = "BazaarPlusPlus";
        }
    }

    private static void SetSectionHeader(RectTransform sectionRoot)
    {
        TextMeshProUGUI? best = null;
        foreach (var label in sectionRoot.GetComponentsInChildren<TextMeshProUGUI>(true))
        {
            if (label.GetComponentInParent<Selectable>() != null)
                continue;
            if (best == null || label.fontSize > best.fontSize)
                best = label;
        }

        if (best != null)
            best.text = "BazaarPlusPlus";
    }

    private static void SetRowLabel(NativeRowView row, string labelText)
    {
        if (row.Toggle != null)
        {
            // The native checkbox can carry multiple copies of its label, including inactive ones.
            foreach (var label in row.Root.GetComponentsInChildren<TextMeshProUGUI>(true))
                label.text = labelText;
            return;
        }

        var best = FindRowLabel(row.Root, row.Choice);
        if (best != null)
            best.text = labelText;
    }

    private static TextMeshProUGUI? FindRowLabel(RectTransform root, TMP_Dropdown? choice)
    {
        TextMeshProUGUI? best = null;
        foreach (var label in root.GetComponentsInChildren<TextMeshProUGUI>(true))
        {
            if (choice != null && label.transform.IsChildOf(choice.transform))
                continue;
            if (best == null || label.fontSize > best.fontSize)
                best = label;
        }
        return best;
    }

    // The language picker uses a subset font. Its inactive template also supplies every
    // option created when the dropdown opens, including after a change of locale.
    private static void ApplyChoiceFont(TMP_Dropdown choice, RectTransform root)
    {
        var font = NotoFontFallbackRuntime._loadedSansPrimary;
        if (font == null)
            font = FindRowLabel(root, choice)?.font;
        if (font == null)
            font = TouchFonts.Body();
        if (font == null)
            return;

        ApplyFont(choice.captionText, font);
        ApplyFont(choice.itemText, font);
        foreach (var label in choice.GetComponentsInChildren<TextMeshProUGUI>(true))
            ApplyFont(label, font);
    }

    private static void ApplyFont(TMP_Text? label, TMP_FontAsset font)
    {
        if (label == null || label.font == font)
            return;
        label.font = font;
        if (font.material != null)
            label.fontSharedMaterial = font.material;
        if (label.gameObject.activeInHierarchy)
            label.ForceMeshUpdate(true, true);
    }

    private static void RemoveDonorRows(RectTransform sectionRoot)
    {
        var toRemove = new List<GameObject>();
        for (var index = 0; index < sectionRoot.childCount; index++)
        {
            var child = sectionRoot.GetChild(index);
            if (
                child.GetComponentInChildren<Button>(true) != null
                || child.GetComponentInChildren<Toggle>(true) != null
                || child.GetComponentInChildren<TMP_Dropdown>(true) != null
            )
                toRemove.Add(child.gameObject);
        }

        foreach (var child in toRemove)
            DestroyImmediate(child);
    }

    private static void RemoveDonorArtifacts(RectTransform sectionRoot)
    {
        TextMeshProUGUI? header = null;
        foreach (var label in sectionRoot.GetComponentsInChildren<TextMeshProUGUI>(true))
        {
            if (label.GetComponentInParent<Selectable>() != null)
                continue;
            if (header == null || label.fontSize > header.fontSize)
                header = label;
        }

        var headerRoot =
            header == null ? null : FindDirectChildAncestor(sectionRoot, header.transform);
        var toRemove = new List<GameObject>();
        for (var index = 0; index < sectionRoot.childCount; index++)
        {
            var child = sectionRoot.GetChild(index);
            if (
                child != headerRoot
                && !child.name.StartsWith(RowObjectPrefix, StringComparison.Ordinal)
            )
                toRemove.Add(child.gameObject);
        }

        foreach (var child in toRemove)
            DestroyImmediate(child);
    }

    private static void RemoveOtherSelectables(RectTransform rowRoot, Selectable keep)
    {
        foreach (var selectable in rowRoot.GetComponentsInChildren<Selectable>(true))
        {
            if (selectable != keep && !selectable.transform.IsChildOf(keep.transform))
                DestroyImmediate(selectable);
        }
    }

    private void GroupToggleRows(RectTransform sectionRoot)
    {
        var pairIndex = 0;
        var controlKinds = new BppSettingsControlKind[_rows.Count];
        for (var index = 0; index < _rows.Count; index++)
            controlKinds[index] = _rows[index].Definition.ControlKind;

        foreach (var group in PlanToggleRowGroups(controlKinds))
        {
            var left = _rows[group.LeftIndex];
            var right = group.RightIndex.HasValue ? _rows[group.RightIndex.Value] : null;

            var preferredHeight =
                right == null
                    ? ResolveRowHeight(left.Root)
                    : Math.Max(ResolveRowHeight(left.Root), ResolveRowHeight(right.Root));
            var siblingIndex = left.Root.GetSiblingIndex();
            if (pairIndex == 0)
                CreateToggleGroupSpacer(sectionRoot, siblingIndex++);

            var pairObject = new GameObject(
                TogglePairObjectPrefix + pairIndex,
                typeof(RectTransform),
                typeof(HorizontalLayoutGroup),
                typeof(LayoutElement)
            );
            var pairRect = pairObject.GetComponent<RectTransform>();
            pairRect.SetParent(sectionRoot, worldPositionStays: false);
            pairRect.SetSiblingIndex(siblingIndex);

            var pairLayout = pairObject.GetComponent<HorizontalLayoutGroup>();
            pairLayout.spacing = ToggleColumnSpacing;
            pairLayout.childAlignment = TextAnchor.UpperLeft;
            pairLayout.childControlWidth = true;
            pairLayout.childControlHeight = true;
            pairLayout.childForceExpandWidth = true;
            pairLayout.childForceExpandHeight = false;

            var pairElement = pairObject.GetComponent<LayoutElement>();
            pairElement.minHeight = preferredHeight;
            pairElement.preferredHeight = preferredHeight;
            pairElement.flexibleWidth = 1f;

            left.Root.SetParent(pairRect, worldPositionStays: false);
            if (right != null)
                right.Root.SetParent(pairRect, worldPositionStays: false);
            else
                CreateTogglePairFiller(pairRect, left.Root);
            pairIndex++;
        }
    }

    internal static IReadOnlyList<(int LeftIndex, int? RightIndex)> PlanToggleRowGroups(
        IReadOnlyList<BppSettingsControlKind> controlKinds
    )
    {
        var groups = new List<(int LeftIndex, int? RightIndex)>();
        for (var index = 0; index < controlKinds.Count; index += 2)
        {
            if (controlKinds[index] != BppSettingsControlKind.Toggle)
                break;

            var rightIndex =
                index + 1 < controlKinds.Count
                && controlKinds[index + 1] == BppSettingsControlKind.Toggle
                    ? index + 1
                    : (int?)null;
            groups.Add((index, rightIndex));
            if (!rightIndex.HasValue)
                break;
        }

        return groups;
    }

    private static void CreateTogglePairFiller(RectTransform pairRoot, RectTransform leftRow)
    {
        var fillerObject = new GameObject(
            TogglePairFillerObjectName,
            typeof(RectTransform),
            typeof(LayoutElement)
        );
        var fillerRect = fillerObject.GetComponent<RectTransform>();
        fillerRect.SetParent(pairRoot, worldPositionStays: false);

        var fillerElement = fillerObject.GetComponent<LayoutElement>();
        fillerElement.minWidth = LayoutUtility.GetMinWidth(leftRow);
        fillerElement.preferredWidth = LayoutUtility.GetPreferredWidth(leftRow);
        fillerElement.flexibleWidth = LayoutUtility.GetFlexibleWidth(leftRow);
    }

    private static void CreateToggleGroupSpacer(RectTransform sectionRoot, int siblingIndex)
    {
        var spacerObject = new GameObject(
            ToggleGroupSpacerObjectName,
            typeof(RectTransform),
            typeof(LayoutElement)
        );
        var spacerRect = spacerObject.GetComponent<RectTransform>();
        spacerRect.SetParent(sectionRoot, worldPositionStays: false);
        spacerRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, 0f);
        spacerRect.SetSiblingIndex(siblingIndex);

        var spacerElement = spacerObject.GetComponent<LayoutElement>();
        spacerElement.minHeight = 0f;
        spacerElement.preferredHeight = 0f;
        spacerElement.flexibleHeight = 0f;
    }

    private static float ResolveRowHeight(RectTransform row)
    {
        var height = LayoutUtility.GetPreferredHeight(row);
        return height > 0f ? height : Math.Max(1f, row.rect.height);
    }

    private static void StripNativeLocalization(Transform root)
    {
        foreach (var localizable in root.GetComponentsInChildren<LocalizableTextComponent>(true))
            DestroyImmediate(localizable);
    }

    private static RectTransform? CloneInactive(RectTransform source, Transform parent, string name)
    {
        var clone = Instantiate(source.gameObject, parent, worldPositionStays: false);
        clone.name = name;
        clone.SetActive(false);
        return clone.GetComponent<RectTransform>();
    }

    private static RectTransform? FindDirectChildAncestor(Transform parent, Transform descendant)
    {
        for (
            var current = descendant;
            current != null && current != parent;
            current = current.parent
        )
        {
            if (current.parent == parent)
                return current as RectTransform;
        }

        return null;
    }

    private static RectTransform? FindSingleSelectableRow(
        RectTransform sectionRoot,
        Selectable donor
    )
    {
        var current = donor.transform as RectTransform;
        if (current == null)
            return null;

        var best = current;
        while (current.parent != null && current.parent != sectionRoot)
        {
            if (current.parent is not RectTransform parent)
                break;
            if (ContainsSelectableOutsideDonor(parent, donor))
                break;

            best = parent;
            current = parent;
        }

        return best;
    }

    private static bool ContainsSelectableOutsideDonor(Transform root, Selectable donor)
    {
        foreach (var selectable in root.GetComponentsInChildren<Selectable>(true))
        {
            if (selectable == donor || selectable.transform.IsChildOf(donor.transform))
                continue;

            return true;
        }

        return false;
    }

    private static int FindEntryIndex(ScrollSpyEntry[] entries, RectTransform sectionRoot)
    {
        for (var index = 0; index < entries.Length; index++)
        {
            if (entries[index].SectionRoot == sectionRoot)
                return index;
        }

        return -1;
    }

    private static string CurrentLanguageCode => PlayerPreferences.Data.LanguageCode;

    // Record each external mutation before applying it so a partial install can roll back.
    private sealed class FooterRollback
    {
        private readonly List<(GameObject Target, bool WasActive)> _hidden = [];
        private RectTransform? _splitContainer;
        private Vector2 _offsetMin;
        private Vector2 _offsetMax;
        private Vector2 _anchoredPosition;

        internal int HiddenCount => _hidden.Count;

        internal void Hide(GameObject target)
        {
            foreach (var (hidden, _) in _hidden)
            {
                if (hidden == target)
                    return;
            }

            _hidden.Add((target, target.activeSelf));
            target.SetActive(false);
        }

        internal void RecordSplitContainer(RectTransform splitContainer)
        {
            if (_splitContainer != null)
                return;

            _splitContainer = splitContainer;
            _offsetMin = splitContainer.offsetMin;
            _offsetMax = splitContainer.offsetMax;
            _anchoredPosition = splitContainer.anchoredPosition;
        }

        internal void Undo()
        {
            foreach (var (target, wasActive) in _hidden)
            {
                if (target != null)
                    target.SetActive(wasActive);
            }

            if (_splitContainer == null)
                return;

            _splitContainer.offsetMin = _offsetMin;
            _splitContainer.offsetMax = _offsetMax;
            _splitContainer.anchoredPosition = _anchoredPosition;
        }
    }

    private sealed class NativeRowView(
        BppSettingsDockDefinition definition,
        RectTransform root,
        Toggle? toggle,
        TMP_Dropdown? choice,
        Button? action
    )
    {
        internal BppSettingsDockDefinition Definition { get; } = definition;
        internal RectTransform Root { get; } = root;
        internal Toggle? Toggle { get; } = toggle;
        internal TMP_Dropdown? Choice { get; } = choice;
        internal Button? Action { get; } = action;
        internal TouchSettingsTargets Targets { get; } = new();
    }
}
