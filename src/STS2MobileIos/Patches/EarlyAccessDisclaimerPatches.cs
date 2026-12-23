using System;
using Godot;

namespace STS2MobileIos.Patches;

// Fixes the early access disclaimer layout on non-16:9 screens. The original
// VBoxContainer uses fixed pixel offsets designed for 1680x1080 that misalign
// on wider or narrower viewports. Keep the text column and its background together.
public static class EarlyAccessDisclaimerPatches
{
    // postfix on MegaCrit.Sts2.Core.Nodes.Screens.MainMenu.NEarlyAccessDisclaimer._Ready
    public static void ReadyPostfix(object __instance)
    {
        try
        {
            var disclaimer = (Control)__instance;
            var image = disclaimer.GetNode<TextureRect>("Image");
            var vbox = image.GetNode<Control>("VBoxContainer");
            image.StretchMode = TextureRect.StretchModeEnum.Scale;
            image.AnchorLeft = image.AnchorRight = 0.5f;
            image.AnchorTop = image.AnchorBottom = 0.5f;
            image.OffsetLeft = -418;
            image.OffsetRight = 418;
            image.OffsetTop = -388;
            image.OffsetBottom = 372;
            vbox.AnchorLeft = vbox.AnchorTop = 0;
            vbox.AnchorRight = vbox.AnchorBottom = 1;
            vbox.OffsetLeft = 64;
            vbox.OffsetRight = -64;
            vbox.OffsetTop = 52;
            vbox.OffsetBottom = -150;
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"[EADisclaimer] ReadyPostfix failed: {ex.Message}");
        }
    }
}
