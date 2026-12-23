using System;
using Godot;
using MegaCrit.Sts2.Core.Localization;

namespace STS2MobileIos.Patches;

// Replaces the desktop resolution dropdown with a UI scale selector for mobile.
// Only the root window owns the zoom.
public static class UiScalePatches
{
    public static int UiScalePercent { get; private set; } = FramePolicy.DefaultZoom;
    public static event Action UiScaleChanged;
    private static bool _uiScaleLoaded = false;

    public static void EnsureUiScaleLoaded()
    {
        if (_uiScaleLoaded)
            return;
        _uiScaleLoaded = true;
        try
        {
            var path = ProjectSettings.GlobalizePath("user://ui_scale_v3.cfg");
            bool legacy = !System.IO.File.Exists(path);
            if (legacy) path = ProjectSettings.GlobalizePath("user://ui_scale_v2.cfg");
            if (System.IO.File.Exists(path)
                && int.TryParse(System.IO.File.ReadAllText(path).Trim(), out int val)
                && val is >= FramePolicy.MinZoom and <= FramePolicy.MaxZoom)
                UiScalePercent = FramePolicy.ImportZoom(val, legacy);
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void SaveUiScale()
    {
        try
        {
            var path = ProjectSettings.GlobalizePath("user://ui_scale_v3.cfg");
            System.IO.File.WriteAllText(path, UiScalePercent.ToString());
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    public static void ApplyScaledContentSize(Window window)
    {
        MobileRuntime.Fit(window);
    }

    public static void ApplyUiScale()
    {
        EnsureUiScaleLoaded();
        try
        {
            var window = ((SceneTree)Engine.GetMainLoop()).Root;
            ApplyScaledContentSize(window);
            PatchHelper.Log(
                $"UI Scale: {FramePolicy.DisplayPercent(UiScalePercent)}% -> ContentScaleSize {window.ContentScaleSize}"
            );
            UiScaleChanged?.Invoke();
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"Failed to apply UI scale: {ex.Message}");
        }
    }

    // prefix on MegaCrit.Sts2.Core.Nodes.Screens.Settings.NResolutionDropdown.RefreshEnabled.
    // Always enable the dropdown since mobile has no windowed/fullscreen toggle.
    public static bool RefreshEnabledPrefix(object __instance)
    {
        try
        {
            var enableMethod = PatchHelper.Method(__instance.GetType(), "Enable");
            enableMethod?.Invoke(__instance, null);
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"{ex.GetType().Name}: {ex.Message}");
        }
        return false;
    }

    // prefix on MegaCrit.Sts2.Core.Nodes.Screens.Settings.NResolutionDropdown.PopulateDropdownItems.
    // Replaces resolution entries with scale percentage options.
    public static bool PopulateScaleItemsPrefix(object __instance)
    {
        try
        {
            var instType = __instance.GetType();
            PatchHelper.Method(instType, "ClearDropdownItems").Invoke(__instance, null);

            var dropdownItems = (Node)
                PatchHelper.Field(instType, "_dropdownItems").GetValue(__instance);
            var scene = (PackedScene)
                PatchHelper.Field(instType, "_dropdownItemScene").GetValue(__instance);

            for (int scale = FramePolicy.MinZoom; scale <= FramePolicy.MaxZoom; scale += FramePolicy.Step)
            {
                var item = scene.Instantiate(PackedScene.GenEditState.Disabled);
                dropdownItems.AddChild(item);
                item.Connect(
                    "Selected",
                    new Callable((GodotObject)__instance, "OnDropdownItemSelected")
                );
                item.Call("Init", new Vector2I(scale, 0));
            }

            dropdownItems.GetParent().Call("RefreshLayout");
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"PopulateScaleItems failed: {ex.Message}");
        }
        return false;
    }

    // prefix on MegaCrit.Sts2.Core.Nodes.Screens.Settings.NResolutionDropdown.RefreshCurrentlySelectedResolution.
    // Shows the current scale percentage in the dropdown label.
    public static bool RefreshScaleLabelPrefix(object __instance)
    {
        EnsureUiScaleLoaded();
        try
        {
            var label = (GodotObject)
                PatchHelper.Field(__instance.GetType(), "_currentOptionLabel").GetValue(__instance);
            label.Call("SetTextAutoSize", $"{FramePolicy.DisplayPercent(UiScalePercent)}%");
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"{ex.GetType().Name}: {ex.Message}");
        }
        return false;
    }

    // prefix on MegaCrit.Sts2.Core.Nodes.Screens.Settings.NResolutionDropdown.OnDropdownItemSelected.
    // Applies the selected scale, saves it, and updates the label.
    public static bool ScaleItemSelectedPrefix(object __instance, object nDropdownItem)
    {
        try
        {
            var resField = PatchHelper.Field(nDropdownItem.GetType(), "resolution");
            var resolution = (Vector2I)resField.GetValue(nDropdownItem);
            if (resolution.Y != 0)
                return true;

            int newScale = FramePolicy.Zoom(resolution.X);
            PatchHelper.Method(__instance.GetType(), "CloseDropdown").Invoke(__instance, null);
            if (newScale == UiScalePercent)
                return false;

            UiScalePercent = newScale;
            SaveUiScale();
            ApplyUiScale();

            var label = (GodotObject)
                PatchHelper.Field(__instance.GetType(), "_currentOptionLabel").GetValue(__instance);
            label.Call("SetTextAutoSize", $"{FramePolicy.DisplayPercent(UiScalePercent)}%");
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"ScaleItemSelected failed: {ex.Message}");
        }
        return false;
    }

    // prefix on MegaCrit.Sts2.Core.Nodes.Screens.Settings.NResolutionDropdownItem.Init.
    // Initializes dropdown items with scale percentage text instead of resolution.
    public static bool ResolutionItemInitPrefix(object __instance, Vector2I setResolution)
    {
        if (setResolution.Y != 0)
            return true;

        try
        {
            PatchHelper
                .Field(__instance.GetType(), "resolution")
                .SetValue(__instance, setResolution);
            var label = (GodotObject)
                PatchHelper.Field(__instance.GetType(), "_label").GetValue(__instance);
            label.Call("SetTextAutoSize", $"{FramePolicy.DisplayPercent(setResolution.X)}%");
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"{ex.GetType().Name}: {ex.Message}");
        }
        return false;
    }

    // postfix on MegaCrit.Sts2.Core.Nodes.Screens.Settings.NSettingsScreen.LocalizeLabels.
    // Renames the "Resolution" label to "UI Scale" in the settings screen.
    public static void LocalizeLabelsPostfix(object __instance)
    {
        try
        {
            var screen = (Node)__instance;
            var graphicsPanel = screen.GetNode("%GraphicsSettings");
            var content = (Node)((GodotObject)graphicsPanel).Get("Content");
            var resNode = content.GetNode("WindowedResolution");
            var label = (GodotObject)resNode.GetNode("Label");
            label.Set("text", LocManager.Instance?.Language?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true ? "界面缩放" : "UI Scale");
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"LocalizeLabels postfix failed: {ex.Message}");
        }
    }

    // prefix on MegaCrit.Sts2.Core.Nodes.CommonUi.NGlobalUi.OnWindowChange.
    // Reapplies the scaled content size when the window changes (e.g. rotation).
    public static bool GlobalUiWindowChangePrefix(object __instance)
    {
        return HandleResize();
    }

    public static bool MainMenuWindowChangePrefix()
    {
        return HandleResize();
    }

    private static bool HandleResize()
    {
        try
        {
            EnsureUiScaleLoaded();
            ApplyScaledContentSize(((SceneTree)Engine.GetMainLoop()).Root);
            return false;
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"Window layout failed: {ex.Message}");
            return true;
        }
    }
}
