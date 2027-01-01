#nullable enable

namespace BazaarPlusPlus.Game.NetworkLatency;

public readonly record struct NetworkLatencyWidthPlan(
    float CardWidth,
    float TitleAvailableWidth,
    float TipAvailableWidth,
    float PingLabelWidth,
    float PingValueMaxWidth,
    float NodeLabelWidth,
    float NodeValueMaxWidth,
    bool StackNodeCode,
    float NodeCityAvailableWidth,
    bool NeedsTitleWrap,
    bool NeedsTipWrap,
    bool NeedsPingValueWrap,
    bool NeedsNodeCityWrap
);

public readonly record struct NetworkLatencyCardGeometry(
    float CardWidth,
    float CardHeight,
    float PadX,
    float RowWidth,
    float HeaderIconLeft,
    float HeaderIconTop,
    float HeaderIconSize,
    float TitleLeft,
    float TitleTop,
    float TitleWidth,
    float TitleHeight,
    float TipLeft,
    float TipTop,
    float TipWidth,
    float TipHeight,
    float DividerTop,
    float DividerHeight,
    float PingRowTop,
    float PingRowHeight,
    float PingLabelWidth,
    float PingValueMaxWidth,
    float PingUnitGap,
    float NodeRowTop,
    float NodeRowHeight,
    float NodeLabelWidth,
    float NodeValueMaxWidth,
    float NodeCityWidth,
    float NodeCityHeight,
    float NodeCodeTopOffset,
    float NodeCodeHeight,
    bool StackNodeCode,
    float NodeCodeGap
);

public static class NetworkLatencyCardLayout
{
    public const float MinCardWidth = 216f;
    public const float MaxCardWidth = 348f;

    public const float PadXUnits = 16f;
    public const float PadYUnits = 12f;
    public const float HeaderIconUnits = 16f;
    public const float HeaderIconOpticalLeftUnits = 2f;
    public const float HeaderTitleOffsetUnits = 20f;
    public const float HeaderLineHeightUnits = 22f;
    public const float TipGapUnits = 2f;
    public const float TipLineHeightUnits = 18f;
    public const float DividerGapUnits = 8f;
    public const float DividerHeightUnits = 1f;
    public const float RowHeightUnits = 21f;
    public const float RowGapUnits = 2f;
    public const float StackedLineGapUnits = 2f;
    public const float MinKeyValueGapUnits = 20f;
    public const float PingUnitGapUnits = 4f;
    public const float NodeCodeGapUnits = 4f;
    public const float TextSafetySlackUnits = 8f;

    // Shortest single-line card without Tip (12 + 22 + 8 + 1 + 8 + 21 + 2 + 21 + 12 = 107).
    public const float MinCardHeightUnits = 107f;

    // Conservative single-line height with Tip (12 + 22 + 2 + 18 + 8 + 1 + 8 + 21 + 2 + 21 + 12 = 127).
    public const float BaselinePopoverHeightUnits = 128f;

    public static NetworkLatencyWidthPlan ComputeWidth(
        float scale,
        float availableWidth,
        bool hasTip,
        float titleSingleLineWidth,
        float tipSingleLineWidth,
        float pingLabelWidth,
        float pingValueWidth,
        float nodeLabelWidth,
        float nodeCitySingleLineWidth,
        float nodeCodeWidth = 0f,
        bool hasPingUnit = false,
        bool hasExplicitTitleBreak = false,
        bool hasExplicitTipBreak = false
    )
    {
        var s = scale > 0f && float.IsFinite(scale) ? scale : 1f;
        var avail =
            availableWidth > 0f && float.IsFinite(availableWidth)
                ? availableWidth
                : MaxCardWidth * s;

        var minW = Math.Min(MinCardWidth * s, avail);
        var maxW = Math.Max(minW, Math.Min(MaxCardWidth * s, avail));
        var slack = TextSafetySlackUnits * s;
        var pad2 = 2f * PadXUnits * s;

        var safeTitleW = Sanitize(titleSingleLineWidth);
        var safeTipW = hasTip ? Sanitize(tipSingleLineWidth) : 0f;
        var safePingLblW = Sanitize(pingLabelWidth);
        var safePingValW = Sanitize(pingValueWidth);
        var safeNodeLblW = Sanitize(nodeLabelWidth);
        var safeNodeCityW = Sanitize(nodeCitySingleLineWidth);
        var safeNodeCodeW = Sanitize(nodeCodeWidth);
        var codeGap = safeNodeCodeW > 0f ? NodeCodeGapUnits * s : 0f;
        var nodeSingleLineW = safeNodeCityW + codeGap + safeNodeCodeW;

        var kvGap = MinKeyValueGapUnits * s;
        var minPingLblBox = Math.Max(28f * s, safePingLblW + 6f * s);
        var minNodeLblBox = Math.Max(28f * s, safeNodeLblW + 6f * s);

        var neededHeader = pad2 + HeaderTitleOffsetUnits * s + safeTitleW + slack;
        var neededTip = hasTip ? pad2 + safeTipW + slack : 0f;
        var neededPing = pad2 + minPingLblBox + kvGap + safePingValW + slack;
        var neededNode = pad2 + minNodeLblBox + kvGap + nodeSingleLineW + slack;

        var rawNeeded = Math.Max(
            Math.Max(minW, neededHeader),
            Math.Max(neededTip, Math.Max(neededPing, neededNode))
        );
        var cardWidth = Math.Min(avail, MathF.Ceiling(Math.Clamp(rawNeeded, minW, maxW)));

        var rowWidth = Math.Max(s, cardWidth - pad2);
        var titleAvail = Math.Max(s, rowWidth - HeaderTitleOffsetUnits * s);
        var tipAvail = rowWidth;

        var maxLabelShare = rowWidth * 0.44f;
        var pLabelW = Math.Clamp(
            safePingLblW + 6f * s,
            Math.Min(28f * s, maxLabelShare),
            maxLabelShare
        );
        var pValMaxW = Math.Max(16f * s, rowWidth - pLabelW - 8f * s);

        var nLabelW = Math.Clamp(
            safeNodeLblW + 6f * s,
            Math.Min(28f * s, maxLabelShare),
            maxLabelShare
        );
        var nValMaxW = Math.Max(24f * s, rowWidth - nLabelW - 8f * s);

        var hasSeparateCode = safeNodeCodeW > 0f;
        var stackNodeCode = hasSeparateCode && nodeSingleLineW + 2f * s > nValMaxW;
        var nodeCityAvail =
            stackNodeCode || !hasSeparateCode
                ? nValMaxW
                : Math.Max(16f * s, nValMaxW - safeNodeCodeW - codeGap);

        return new NetworkLatencyWidthPlan(
            CardWidth: cardWidth,
            TitleAvailableWidth: titleAvail,
            TipAvailableWidth: tipAvail,
            PingLabelWidth: pLabelW,
            PingValueMaxWidth: pValMaxW,
            NodeLabelWidth: nLabelW,
            NodeValueMaxWidth: nValMaxW,
            StackNodeCode: stackNodeCode,
            NodeCityAvailableWidth: nodeCityAvail,
            NeedsTitleWrap: hasExplicitTitleBreak || safeTitleW + 2f * s > titleAvail,
            NeedsTipWrap: hasTip && (hasExplicitTipBreak || safeTipW + 2f * s > tipAvail),
            NeedsPingValueWrap: !hasPingUnit && safePingValW + 2f * s > pValMaxW,
            NeedsNodeCityWrap: safeNodeCityW + 2f * s > nodeCityAvail
        );
    }

    public static NetworkLatencyCardGeometry ComputeGeometry(
        NetworkLatencyWidthPlan plan,
        float scale,
        bool hasTip,
        float measuredTitleHeight,
        float measuredTipHeight,
        float measuredPingValueHeight = 0f,
        float measuredNodeCityHeight = 0f,
        float measuredNodeCodeHeight = 0f
    )
    {
        var s = scale > 0f && float.IsFinite(scale) ? scale : 1f;
        var padX = PadXUnits * s;
        var padY = PadYUnits * s;
        var rowWidth = Math.Max(s, plan.CardWidth - 2f * padX);

        var baseTitleH = HeaderLineHeightUnits * s;
        var titleH = Math.Max(baseTitleH, MathF.Ceiling(Sanitize(measuredTitleHeight)) + 2f * s);

        var iconSize = HeaderIconUnits * s;
        var iconLeft = (PadXUnits - HeaderIconOpticalLeftUnits) * s;
        var iconLineH = plan.NeedsTitleWrap ? baseTitleH : Math.Min(titleH, baseTitleH + 4f * s);
        var iconTop = padY + Math.Max(0f, (iconLineH - iconSize) * 0.5f);

        var titleLeft = (PadXUnits + HeaderTitleOffsetUnits) * s;
        var titleTop = padY;

        var tipLeft = padX;
        var tipTop = titleTop + titleH + TipGapUnits * s;
        var baseTipH = TipLineHeightUnits * s;
        var tipH = !hasTip
            ? 0f
            : Math.Max(baseTipH, MathF.Ceiling(Sanitize(measuredTipHeight)) + 2f * s);

        var headerBlockBottom = hasTip ? tipTop + tipH : titleTop + titleH;
        var dividerGap = DividerGapUnits * s;
        var dividerTop = headerBlockBottom + dividerGap;
        var dividerHeight = Math.Max(1f, DividerHeightUnits * s);

        var baseRowH = RowHeightUnits * s;
        var rowGap = RowGapUnits * s;

        var pingRowH = Math.Max(
            baseRowH,
            MathF.Ceiling(Sanitize(measuredPingValueHeight)) + 2f * s
        );

        float nodeCityH;
        float nodeCodeTopOffset;
        float nodeCodeH;
        float nodeRowH;
        if (plan.StackNodeCode)
        {
            nodeCityH = Math.Max(18f * s, MathF.Ceiling(Sanitize(measuredNodeCityHeight)) + 2f * s);
            nodeCodeTopOffset = nodeCityH + StackedLineGapUnits * s;
            nodeCodeH = Math.Max(15f * s, MathF.Ceiling(Sanitize(measuredNodeCodeHeight)) + 2f * s);
            nodeRowH = Math.Max(baseRowH, nodeCodeTopOffset + nodeCodeH);
        }
        else
        {
            nodeCityH = Math.Max(
                baseRowH,
                MathF.Ceiling(Sanitize(measuredNodeCityHeight)) + 2f * s
            );
            nodeCodeTopOffset = 0f;
            nodeCodeH = nodeCityH;
            nodeRowH = nodeCityH;
        }

        var pingRowTop = dividerTop + dividerHeight + dividerGap;
        var nodeRowTop = pingRowTop + pingRowH + rowGap;
        var cardHeight = MathF.Ceiling(nodeRowTop + nodeRowH + padY);

        return new NetworkLatencyCardGeometry(
            CardWidth: plan.CardWidth,
            CardHeight: cardHeight,
            PadX: padX,
            RowWidth: rowWidth,
            HeaderIconLeft: iconLeft,
            HeaderIconTop: iconTop,
            HeaderIconSize: iconSize,
            TitleLeft: titleLeft,
            TitleTop: titleTop,
            TitleWidth: plan.TitleAvailableWidth,
            TitleHeight: titleH,
            TipLeft: tipLeft,
            TipTop: tipTop,
            TipWidth: plan.TipAvailableWidth,
            TipHeight: tipH,
            DividerTop: dividerTop,
            DividerHeight: dividerHeight,
            PingRowTop: pingRowTop,
            PingRowHeight: pingRowH,
            PingLabelWidth: plan.PingLabelWidth,
            PingValueMaxWidth: plan.PingValueMaxWidth,
            PingUnitGap: PingUnitGapUnits * s,
            NodeRowTop: nodeRowTop,
            NodeRowHeight: nodeRowH,
            NodeLabelWidth: plan.NodeLabelWidth,
            NodeValueMaxWidth: plan.NodeValueMaxWidth,
            NodeCityWidth: plan.NodeCityAvailableWidth,
            NodeCityHeight: nodeCityH,
            NodeCodeTopOffset: nodeCodeTopOffset,
            NodeCodeHeight: nodeCodeH,
            StackNodeCode: plan.StackNodeCode,
            NodeCodeGap: NodeCodeGapUnits * s
        );
    }

    public static bool ContainsExplicitLineBreak(string? text) =>
        !string.IsNullOrEmpty(text) && (text.IndexOf('\n') >= 0 || text.IndexOf('\r') >= 0);

    private static float Sanitize(float value) => value > 0f && float.IsFinite(value) ? value : 0f;
}
