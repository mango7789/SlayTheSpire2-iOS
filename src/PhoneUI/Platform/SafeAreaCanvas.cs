namespace STS2Mobile.Platform;

// The native iOS export only supports landscape. The full window is drawn.
// Insets are applied to controls in LandscapeSafeArea.
public static class SafeAreaCanvas
{
    public const int PortraitWidth = 1080, MinPortraitHeight = 1920, MaxPortraitHeight = 2600;
    public static bool IsPortrait => false;
    public static ScreenFit ScreenFit => ScreenFit.FullScreen;
    internal static float Points { get; set; } = 375f;
    public static double ShortEdgePoints() => Points;
    public static double SideInset() => 0;
    public static double TopInset() => 0;
    public static string? DebugState() => null;
}
