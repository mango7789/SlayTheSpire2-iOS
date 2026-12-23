using System;
using System.Runtime.InteropServices;
using Godot;
using MegaCrit.Sts2.Core.Saves;

namespace STS2MobileIos.Patches;

public static class MobileRuntime
{
    private static bool _applying, _started;
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC)] private static extern IntPtr objc_msgSend(IntPtr obj, IntPtr selector);

    private static int Thermal()
    {
        if (!OperatingSystem.IsIOS()) return 0;
        var info = objc_msgSend(objc_getClass("NSProcessInfo"), sel_registerName("processInfo"));
        return (int)objc_msgSend(info, sel_registerName("thermalState"));
    }

    public static void Fit(Window root)
    {
        if (_applying || root.Size.X < root.Size.Y) return;
        _applying = true;
        try
        {
            var size = root.Size;
            var (w,h) = FramePolicy.Canvas(size.X, size.Y, UiScalePatches.UiScalePercent);
            var target = new Vector2I(w,h);
            if (root.ContentScaleAspect != Window.ContentScaleAspectEnum.Expand)
                root.ContentScaleAspect = Window.ContentScaleAspectEnum.Expand;
            if (root.ContentScaleMode != Window.ContentScaleModeEnum.CanvasItems)
                root.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
            if (root.ContentScaleSize != target) root.ContentScaleSize = target;
        }
        finally { _applying = false; }
    }

    public static void EnterTreePostfix(Node __instance)
    {
        if (_started) return;
        _started = true;
        var tree = __instance.GetTree();
        UiScalePatches.EnsureUiScaleLoaded();
        void Refresh()
        {
            try
            {
                Fit(tree.Root);
                if (!tree.Paused)
                {
                    int cap = FramePolicy.Cap(SaveManager.Instance?.SettingsSave?.FpsLimit ?? 60, Thermal());
                    if (Engine.MaxFps != cap) Engine.MaxFps = cap;
                }
            }
            catch (Exception ex) { PatchHelper.Log($"Mobile display: {ex.Message}"); }
        }
        Refresh();
        var layout = new STS2Mobile.GameHost.PhoneLayout { AddSyncButton = ManualSyncMenu.Attach };
        void Rescale() => layout.Refresh();
        layout.Attach(tree);
        UiScalePatches.UiScaleChanged += Rescale;
        __instance.TreeExiting += () =>
        {
            UiScalePatches.UiScaleChanged -= Rescale;
            layout.Detach();
        };
        // No on-screen counters. Sample session frame intervals with a fixed histogram.
        var meter = new FrameMeter();
        tree.ProcessFrame += meter.Tick;
        __instance.TreeExiting += () => tree.ProcessFrame -= meter.Tick;
        // UIKit can report provisional insets during first layout or rotation.
        // The timer and signal belong to this scene, never the static patch.
        var timer = new Godot.Timer { WaitTime = 2, IgnoreTimeScale = true, Autostart = true };
        timer.Timeout += Refresh;
        __instance.CallDeferred(Node.MethodName.AddChild, timer);
        tree.Root.SizeChanged += Refresh;
        __instance.TreeExiting += () => { tree.Root.SizeChanged -= Refresh; _started = false; };
    }
}
