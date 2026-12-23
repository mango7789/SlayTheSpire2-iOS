using Godot;
using STS2Mobile.GameHost;
using STS2Mobile.Platform;

namespace STS2MobileIos.Patches;

public static class PhoneAnchors
{
    public static bool DisableShare() => false;

    public static void MapLegend(Control __instance, ref float __result) =>
        __result = PhoneLayout.LegendLeft(__instance.GetWindow());

    // The original tween expects coordinates local to CombatUi, which already
    // excludes the sensor and home indicator. Never add those insets twice.
    public static void EndTurn(Control __instance, ref Vector2 __result)
    {
        if (__instance.GetParent() is not Control ui) return;
        var pos = PhoneMetrics.EndTurn(ui.Size.X, ui.Size.Y);
        __result = new Vector2(pos.x, pos.y);
    }

    public static void HideTurn(Control __instance, ref Vector2 __result)
    {
        if (__instance.GetParent() is not Control ui) return;
        __result = new Vector2(PhoneMetrics.EndTurn(ui.Size.X, ui.Size.Y).x,
            __instance.GetWindow().GetVisibleRect().Size.Y + 24);
    }
}
