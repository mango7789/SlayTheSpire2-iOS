using System;

namespace STS2MobileIos.Patches;

public static class FramePolicy
{
    public static int Cap(int requested, int thermal)
    {
        int limit = thermal >= 3 ? 30 : thermal == 2 ? 40 : 60;
        return requested > 0 ? Math.Min(requested, limit) : limit;
    }

    // Stored and layout values are in the original canvas units. Only the
    // displayed percentage is rounded, so saved choices and pixels stay exact.
    public const int MinZoom = 100, MaxZoom = 150, Step = 10, DefaultZoom = 130;
    public static int DisplayPercent(int canvasZoom) =>
        (100 * Zoom(canvasZoom) + DefaultZoom / 2) / DefaultZoom;

    public static int Zoom(int percent) =>
        Math.Clamp((Math.Clamp(percent, MinZoom, MaxZoom) + Step / 2) / Step * Step, MinZoom, MaxZoom);

    public static int ImportZoom(int value, bool legacy) =>
        legacy && value == 120 ? DefaultZoom : Zoom(value);

    // Use the physical aspect ratio. Only interactive content needs safe insets.
    public static (int width, int height) Canvas(int width, int height, int percent)
    {
        if (width <= 0 || height <= 0 || width < height) return (1920, 1080);
        double aspect = (double)width / height;
        // The same transform drives world, HUD, menus and input. Reserve enough
        // width at maximum zoom for the two settings columns on narrow tablets.
        double baseHeight = Math.Max(1296, 1680 * (MaxZoom / 100d) / aspect);
        int h = (int)Math.Round(baseHeight * 100 / Zoom(percent));
        return ((int)Math.Round(h * aspect), h);
    }
}
