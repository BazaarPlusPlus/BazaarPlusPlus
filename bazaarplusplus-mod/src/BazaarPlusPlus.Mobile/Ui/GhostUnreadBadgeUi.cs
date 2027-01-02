#nullable enable
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.Ui;

// Procedural 9-sliced warm-gold unread badge pill with a 2u dark outline and 8u soft gold glow.
internal static class GhostUnreadBadgeUi
{
    internal const string BadgeObjectName = "BppGhostUnreadBadge";

    private const float BadgeHeight = 20f;
    private const float MinBadgeWidth = 20f;
    private const float HorizontalPadding = 6f;
    private const float FontSize = 12f;
    private const float GlowOutset = 8f;
    private const int TextureSize = 108;
    private const float PixelsPerUnitMultiplier = 3f;
    private const float SliceBorderPixels = 53f;

    private static Texture2D? _texture;
    private static Sprite? _sprite;

    internal static Sprite GetPillSprite()
    {
        if (_sprite != null && _texture != null)
            return _sprite;

        var texture = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, false)
        {
            name = "BppGhostUnreadBadgePill",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.DontUnloadUnusedAsset,
        };

        var pixels = new Color[TextureSize * TextureSize];
        const float center = TextureSize * 0.5f;
        // 1u = 3px: fill radius 10u (30px), 2u outline (36px), 6u outer halo (54px total).
        const float fillRadius = 30f;
        const float outlineRadius = 36f;
        const float glowRadius = 54f;
        const float feather = 1.5f;

        var topGold = InGameTheme.AccentBright;
        var bottomGold = InGameTheme.Accent;
        var outline = InGameTheme.Outline;

        for (var y = 0; y < TextureSize; y++)
        {
            var tGrad = Math.Clamp((y + 0.5f - (center - fillRadius)) / (2f * fillRadius), 0f, 1f);
            var fillColor = Color.Lerp(bottomGold, topGold, tGrad);

            for (var x = 0; x < TextureSize; x++)
            {
                var dx = x + 0.5f - center;
                var dy = y + 0.5f - center;
                var dist = MathF.Sqrt(dx * dx + dy * dy);

                if (dist >= glowRadius)
                {
                    pixels[y * TextureSize + x] = Color.clear;
                    continue;
                }

                var fillCov = SmoothStep(
                    fillRadius + feather * 0.5f,
                    fillRadius - feather * 0.5f,
                    dist
                );
                var outlineCov = SmoothStep(
                    outlineRadius + feather * 0.5f,
                    outlineRadius - feather * 0.5f,
                    dist
                );

                var glowT = Math.Clamp((glowRadius - dist) / (glowRadius - outlineRadius), 0f, 1f);
                var glowAlpha = 0.52f * glowT * glowT;
                var bg = InGameTheme.WithAlpha(topGold, glowAlpha);

                var rgb = Color.Lerp(bg, outline, outlineCov);
                var alpha = Math.Max(glowAlpha, outlineCov);

                if (fillCov > 0.001f)
                {
                    rgb = Color.Lerp(rgb, fillColor, fillCov);
                    alpha = Math.Max(alpha, fillCov);
                }

                pixels[y * TextureSize + x] = InGameTheme.WithAlpha(rgb, alpha);
            }
        }

        texture.SetPixels(pixels);
        var sprite = Sprite.Create(
            texture,
            new Rect(0, 0, TextureSize, TextureSize),
            new Vector2(0.5f, 0.5f),
            100f,
            0,
            SpriteMeshType.FullRect,
            Vector4.one * SliceBorderPixels
        );
        sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
        texture.Apply(false, true);

        _texture = texture;
        _sprite = sprite;
        return sprite;
    }

    internal static void SyncMenuButtonBadge(
        Transform? menuButtonTransform,
        string badgeText,
        TMP_FontAsset? fallbackFont = null,
        Action<TMP_Text>? configureLabel = null
    )
    {
        SyncBadge(
            menuButtonTransform,
            badgeText,
            anchor: new Vector2(1f, 1f),
            pivot: new Vector2(0.5f, 0.5f),
            anchoredPosition: new Vector2(-10f, -4f),
            fallbackFont,
            configureLabel
        );
    }

    internal static void SyncMenuRowBadge(
        Transform? rowTransform,
        string badgeText,
        TMP_FontAsset? fallbackFont = null,
        Action<TMP_Text>? configureLabel = null
    )
    {
        SyncBadge(
            rowTransform,
            badgeText,
            anchor: new Vector2(1f, 0.5f),
            pivot: new Vector2(1f, 0.5f),
            anchoredPosition: new Vector2(-12f, 0f),
            fallbackFont,
            configureLabel
        );
    }

    internal static void HideBadge(Transform? parent)
    {
        if (parent == null)
            return;
        var existing = parent.Find(BadgeObjectName);
        if (existing != null && existing.gameObject.activeSelf)
            existing.gameObject.SetActive(false);
    }

    private static void SyncBadge(
        Transform? parent,
        string badgeText,
        Vector2 anchor,
        Vector2 pivot,
        Vector2 anchoredPosition,
        TMP_FontAsset? fallbackFont,
        Action<TMP_Text>? configureLabel
    )
    {
        if (parent == null)
            return;

        var existing = parent.Find(BadgeObjectName);
        if (string.IsNullOrEmpty(badgeText))
        {
            if (existing != null && existing.gameObject.activeSelf)
                existing.gameObject.SetActive(false);
            return;
        }

        RectTransform root;
        TextMeshProUGUI label;
        if (existing == null)
        {
            var font = ResolveFont(parent, fallbackFont);
            if (font == null)
                return;

            var go = new GameObject(BadgeObjectName);
            root = go.AddComponent<RectTransform>();
            root.SetParent(parent, false);
            root.anchorMin = anchor;
            root.anchorMax = anchor;
            root.pivot = pivot;
            root.anchoredPosition = anchoredPosition;
            root.localScale = Vector3.one;

            var layoutElement = go.AddComponent<LayoutElement>();
            layoutElement.ignoreLayout = true;

            var pillGo = new GameObject("Pill");
            var pillRect = pillGo.AddComponent<RectTransform>();
            pillRect.SetParent(root, false);
            pillRect.anchorMin = Vector2.zero;
            pillRect.anchorMax = Vector2.one;
            pillRect.offsetMin = new Vector2(-GlowOutset, -GlowOutset);
            pillRect.offsetMax = new Vector2(GlowOutset, GlowOutset);

            var pillImage = pillRect.gameObject.AddComponent<Image>();
            pillImage.sprite = GetPillSprite();
            pillImage.type = Image.Type.Sliced;
            pillImage.pixelsPerUnitMultiplier = PixelsPerUnitMultiplier;
            pillImage.color = Color.white;
            pillImage.raycastTarget = false;

            var labelGo = new GameObject("Count");
            var labelRect = labelGo.AddComponent<RectTransform>();
            labelRect.SetParent(root, false);
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = Vector2.zero;
            labelRect.offsetMax = Vector2.zero;

            label = labelRect.gameObject.AddComponent<TextMeshProUGUI>();
            label.font = font;
            label.fontSize = FontSize;
            label.fontStyle = FontStyles.Bold;
            label.alignment = TextAlignmentOptions.Center;
            label.color = InGameTheme.Dialog;
            label.richText = false;
            label.raycastTarget = false;
            label.overflowMode = TextOverflowModes.Overflow;
            configureLabel?.Invoke(label);
        }
        else
        {
            root = existing.GetComponent<RectTransform>();
            var countTransform = existing.Find("Count");
            label = countTransform != null ? countTransform.GetComponent<TextMeshProUGUI>() : null!;
            if (root == null || label == null)
                return;
            root.anchorMin = anchor;
            root.anchorMax = anchor;
            root.pivot = pivot;
            root.anchoredPosition = anchoredPosition;
        }

        if (!string.Equals(label.text, badgeText, StringComparison.Ordinal))
            label.text = badgeText;

        var preferredWidth = label.GetPreferredValues(badgeText).x;
        var width = Math.Max(MinBadgeWidth, MathF.Ceiling(preferredWidth) + 2f * HorizontalPadding);
        root.sizeDelta = new Vector2(width, BadgeHeight);
        root.SetAsLastSibling();
        if (!root.gameObject.activeSelf)
            root.gameObject.SetActive(true);
    }

    private static TMP_FontAsset? ResolveFont(Transform parent, TMP_FontAsset? fallback)
    {
        var donor = parent.GetComponentInChildren<TMP_Text>(includeInactive: true);
        if (donor != null && donor.font != null)
            return donor.font;
        return fallback;
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
