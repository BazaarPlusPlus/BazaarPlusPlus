using BazaarPlusPlus.Game.HistoryPanel.Ui;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.Ui;

// design/kit-art.ts generates these plates from the Desktop UI kit's material.
internal sealed class TouchPlates : IDisposable
{
    private readonly List<UnityEngine.Object> _owned = new();

    private TouchPlates() { }

    internal Sprite? HeaderNormal { get; private set; }

    internal Sprite? HeaderSelected { get; private set; }

    internal static TouchPlates? TryLoad()
    {
        var artwork = new TouchPlates();
        try
        {
            artwork.HeaderNormal = artwork.Load(HistoryHeaderArtwork.Normal);
            artwork.HeaderSelected = artwork.Load(HistoryHeaderArtwork.Selected);
            return artwork;
        }
        catch (Exception exception)
        {
            artwork.Dispose();
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Touch,
                    "touch.plates.failed",
                    storm: ["reason_code"]
                ),
                exception,
                ("reason_code", exception.GetType().Name)
            );
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var asset in _owned)
            if (asset != null)
                UnityEngine.Object.Destroy(asset);
        _owned.Clear();
        HeaderNormal = HeaderSelected = null;
    }

    private Sprite Load(string name) =>
        TouchEmbeddedArtwork.LoadAtlas(
            _owned,
            "HistoryPanel." + name,
            borderPixels: HistoryHeaderArtwork.BorderPixels,
            pixelsPerUnit: HistoryHeaderArtwork.PixelsPerUnit
        )[0];
}
