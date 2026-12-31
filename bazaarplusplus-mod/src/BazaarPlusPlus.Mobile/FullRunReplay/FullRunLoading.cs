using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.FullRunReplay;

internal sealed class FullRunLoading : IDisposable
{
    private GameObject? root;

    public void Show(
        FullRunReplayHudSnapshot snapshot,
        TMP_FontAsset font,
        Action<TextMeshProUGUI> cover
    )
    {
        if (root != null)
            return;
        root = UiKit.CreateOverlayCanvas("BPP.FullRunLoading", 29001);
        var panel = UiKit.Fixed(
            "Loading",
            root.transform,
            new(.5f, .22f),
            Vector2.zero,
            new(480, 68)
        );
        FullRunReplayCard.Bronze(panel, 2);
        var label = UiKit
            .Rect("Status", panel, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero)
            .gameObject.AddComponent<TextMeshProUGUI>();
        label.font = font;
        label.fontSize = 28;
        label.alignment = TextAlignmentOptions.Center;
        label.color = InGameTheme.InkBright;
        label.raycastTarget = false;
        var zh = LanguageCodeMatcher.IsChinese(L.CurrentLanguageCode);
        var text = FullRunReplayHudText.FormatPreview(snapshot, zh);
        label.text = zh ? L.ResolveChinese(text) : text;
        cover(label);
    }

    public void Dispose()
    {
        if (root != null)
            UnityEngine.Object.Destroy(root);
        root = null;
    }
}
