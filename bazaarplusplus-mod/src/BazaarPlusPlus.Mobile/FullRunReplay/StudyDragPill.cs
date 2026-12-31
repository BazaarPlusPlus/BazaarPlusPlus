using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;
using UnityEngine.UI;

namespace BazaarPlusPlus.Mobile.FullRunReplay;

internal interface IStudyTouchInput
{
    bool IsDragging { get; }
    void Cancel();
    StudyPointerOutcome UpdateTouch(Func<Vector2, bool> overHud, float? playerBoardTopY, bool zh);
}

internal sealed class StudyDragPill
{
    private const int Radius = 16,
        Diameter = Radius * 2 + 1;
    private static Sprite? capsule;
    private readonly Canvas canvas;
    private readonly RectTransform parent,
        root;
    private readonly Image border;
    private readonly TextMeshProUGUI label;
    private readonly Action<TextMeshProUGUI> cover;
    private readonly float? dp;
    private readonly Func<UnityEngine.Object?, bool>? isAlive;

    internal StudyDragPill(
        Canvas canvas,
        Func<RectTransform, TextMeshProUGUI> createLabel,
        Action<TextMeshProUGUI> cover,
        float? dp = null,
        Func<UnityEngine.Object?, bool>? isAlive = null
    )
    {
        this.canvas = canvas;
        this.cover = cover;
        this.dp = dp;
        this.isAlive = isAlive;
        parent = canvas.GetComponent<RectTransform>();
        root = UiKit.Fixed("StudyDrag", parent, new(.5f, .5f), Vector2.zero, Vector2.zero);
        border = UiKit.Fill(root, InGameTheme.RuleStrong, false);
        var edge = Vector2.one * (dp ?? 2f);
        var fill = UiKit.Rect("Fill", root, Vector2.zero, Vector2.one, edge, -edge);
        var background = UiKit.Fill(fill, InGameTheme.Dialog, false);
        var height = dp * 34 ?? 38;
        if (!Alive(capsule))
            capsule = CreateCapsule();
        border.sprite = background.sprite = capsule;
        border.type = background.type = Image.Type.Sliced;
        border.pixelsPerUnitMultiplier = Diameter / height;
        background.pixelsPerUnitMultiplier = Diameter / (height - 2 * edge.y);
        label = createLabel(fill);
        label.raycastTarget = false;
        label.richText = false;
        label.overflowMode = TextOverflowModes.Ellipsis;
        var inset = new Vector2(12 * (dp ?? 1f), 0);
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = inset;
        label.rectTransform.offsetMax = -inset;
        Hide();
    }

    // Slice a small circle through its center so both ends stay round at any label width.
    private static Sprite CreateCapsule()
    {
        var texture = new Texture2D(Diameter, Diameter, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.DontUnloadUnusedAsset,
        };
        for (var y = -Radius; y <= Radius; y++)
        for (var x = -Radius; x <= Radius; x++)
        {
            var alpha = Mathf.Clamp01(Radius + .5f - Mathf.Sqrt(x * x + y * y));
            texture.SetPixel(x + Radius, y + Radius, InGameTheme.WithAlpha(Color.white, alpha));
        }
        texture.Apply(false, true);
        var sprite = Sprite.Create(
            texture,
            new Rect(0, 0, Diameter, Diameter),
            new Vector2(.5f, .5f),
            100,
            0,
            SpriteMeshType.FullRect,
            Vector4.one * Radius
        );
        sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return sprite;
    }

    private bool Alive(UnityEngine.Object? value) =>
        isAlive != null ? isAlive(value) : value != null;

    internal void Hide()
    {
        if (!Alive(root))
            return;
        var go = root.gameObject;
        if (Alive(go) && go.activeSelf)
            go.SetActive(false);
    }

    internal void Sync(StudyDragVisual? visual)
    {
        if (!Alive(canvas) || !Alive(parent) || !Alive(root) || !Alive(border) || !Alive(label))
            return;
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        if (
            visual is not { } v
            || !RectTransformUtility.ScreenPointToLocalPointInRectangle(
                parent,
                new(v.X, v.Y),
                camera,
                out var point
            )
        )
        {
            Hide();
            return;
        }
        if (!root.gameObject.activeSelf)
        {
            root.SetAsLastSibling();
            root.gameObject.SetActive(true);
        }
        var bounds = parent.rect;
        if (label.text != v.Label)
        {
            label.text = v.Label;
            cover(label);
            var width = label.GetPreferredValues(v.Label).x + 32 * (dp ?? 1f);
            root.sizeDelta = new(
                Mathf.Min(width, Mathf.Min(bounds.width, dp * 300 ?? 340)),
                dp * 34 ?? 38
            );
        }
        border.color = v.ReadyToDrop ? InGameTheme.AccentBright : InGameTheme.RuleStrong;
        label.color = v.ReadyToDrop ? InGameTheme.InkBright : InGameTheme.Ink;
        var half = root.sizeDelta * .5f;
        point.y += dp * 56 ?? 34 / canvas.scaleFactor;
        root.anchoredPosition =
            new Vector2(
                Mathf.Clamp(point.x, bounds.xMin + half.x, bounds.xMax - half.x),
                Mathf.Clamp(point.y, bounds.yMin + half.y, bounds.yMax - half.y)
            ) - bounds.center;
    }
}
