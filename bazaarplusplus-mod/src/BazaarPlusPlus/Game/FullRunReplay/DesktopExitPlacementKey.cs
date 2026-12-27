namespace BazaarPlusPlus.Game.FullRunReplay;

/// <summary>
/// Quantized cache key for Desktop's top-right Exit button placement so any change in
/// resolution, canvas scale, render mode, world camera, root rect, or Settings bar rect
/// invalidates cached placement cleanly.
/// </summary>
internal readonly record struct DesktopExitPlacementKey(
    int ScreenWidth,
    int ScreenHeight,
    int RenderMode,
    int WorldCameraId,
    int ScaleMilli,
    int RootWidthTenths,
    int RootHeightTenths,
    int LeftEdgeTenths,
    int CenterYTenths,
    int GearWidthTenths,
    int GearHeightTenths
)
{
    public static DesktopExitPlacementKey Create(
        int screenWidth,
        int screenHeight,
        int renderMode,
        int worldCameraId,
        float scaleFactor,
        float rootWidth,
        float rootHeight,
        float leftEdge,
        float centerY,
        float gearWidth,
        float gearHeight
    ) =>
        new(
            screenWidth,
            screenHeight,
            renderMode,
            worldCameraId,
            (int)MathF.Round(scaleFactor * 1000f),
            (int)MathF.Round(rootWidth * 10f),
            (int)MathF.Round(rootHeight * 10f),
            (int)MathF.Round(leftEdge * 10f),
            (int)MathF.Round(centerY * 10f),
            (int)MathF.Round(gearWidth * 10f),
            (int)MathF.Round(gearHeight * 10f)
        );
}
