using System;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;

namespace STS2MobileIos.Patches;

// Adds a "Restart Room" button to the in-game pause menu (mobile equivalent of the
// Steam mod "Quick Restart 2"): reloads the most recent run save, dropping you back
// into the current room as it was when you entered it. Core convenience for save-scum
// ("sl") play on mobile where quitting to the main menu and hitting Continue by hand
// is tedious.
//
// Reload strategy — reuse the game's own, fully-tested reload path (the exact sequence
// a player performs manually as "Save & Quit is NOT used" -> quit to menu -> Continue):
//   1. NGame.ReturnToMainMenu(): fades to black, RunManager.CleanUp() (which clears
//      RunState so a fresh load is allowed), and loads the main menu behind the black
//      overlay. CRITICALLY, this does NOT write a save, so the on-disk checkpoint (the
//      room-entry autosave) is preserved untouched — this is what makes "restart room"
//      actually restart the room instead of persisting the messed-up current state.
//   2. NMainMenu.RefreshButtons(): re-reads the run save from disk into _readRunSaveResult.
//   3. Invoke NMainMenu.OnContinueButtonPressed(null): the identical code the Continue
//      button runs — SetUpSavedSingleplayer (increments the reload counter), networking
//      setup, NGame.LoadRun(...) and a fade-in into the reloaded room.
// Because ReturnToMainMenu leaves the screen faded to black and OnContinueButtonPressed
// fades back in only after the room is loaded, there is no visible main-menu flash.
public static class QuickRestartPatch
{
    private const string ButtonName = "RestartRoom";

    private static bool _reloading;

    public static void RestartOnlyPostfix(object __instance)
    {
        AddRestartButton(__instance);
    }

    // 复制原生"保存并退出"按钮(样式/脚本自动一致), 改名改文案, 接一键重开。
    private static void AddRestartButton(object __instance)
    {
        try
        {
            var pauseMenu = (Node)__instance;

            var container = (Control)PatchHelper.Field(pauseMenu.GetType(), "_buttonContainer")
                ?.GetValue(pauseMenu);
            var saveBtn = (Node)PatchHelper.Field(pauseMenu.GetType(), "_saveAndQuitButton")
                ?.GetValue(pauseMenu);

            if (container == null || saveBtn == null)
            {
                PatchHelper.Log("[QuickRestart] _buttonContainer/_saveAndQuitButton not found");
                return;
            }

            // Guard against adding the button twice if _Ready ever runs again.
            if (container.GetNodeOrNull(ButtonName) != null)
                return;

            // Duplicate without DUPLICATE_SIGNALS (flag 1) so the original's code-made
            // Released -> Save&Quit connection is not copied. Keeps groups(2), scripts(4)
            // and scene instantiation(8) => flags = 14.
            var dup = saveBtn.Duplicate(14);
            dup.Name = ButtonName;

            var label = dup.GetNodeOrNull<MegaLabel>("Label");
            if (label != null)
                label.SetTextAutoSize(RestartLabelText());

            container.AddChild(dup);
            // Place it directly under "Resume" (index 0) for quick reach during sl play.
            container.MoveChild(dup, 1);

            ((NClickableControl)dup).Released += OnRestartPressed;

            PatchHelper.Log("[QuickRestart] Added Restart Room button to pause menu");
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"[QuickRestart] AddRestartButton failed: {ex}");
            return;
        }
    }

    private static string RestartLabelText() =>
        LocManager.Instance?.Language?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true
            ? "快速重开" : "Quick Restart";

    // Released signal handler (ReleasedEventHandler => one NClickableControl arg).
    private static void OnRestartPressed(NClickableControl _)
    {
        if (!_reloading) TaskHelper.RunSafely(ReloadCurrentRunAsync());
    }

    private static async Task ReloadCurrentRunAsync()
    {
        _reloading = true;
        try
        {
            var game = NGame.Instance;
            if (game == null)
            {
                PatchHelper.Log("[QuickRestart] NGame.Instance is null");
                return;
            }

            // Tear down to the main menu behind a black fade WITHOUT saving, so the
            // on-disk checkpoint is preserved and RunState is cleared for a fresh load.
            await game.ReturnToMainMenu();

            var menu = game.MainMenu;
            if (menu == null)
            {
                PatchHelper.Log("[QuickRestart] MainMenu not available after ReturnToMainMenu");
                return;
            }

            // Re-read the run save from disk into the main menu's cached result.
            menu.RefreshButtons();

            // Run the exact Continue-button logic (private) to reload the run.
            var mi = PatchHelper.Method(menu.GetType(), "OnContinueButtonPressed");
            if (mi == null)
            {
                PatchHelper.Log("[QuickRestart] OnContinueButtonPressed not found");
                return;
            }

            if (mi.Invoke(menu, new object[] { null }) is Task continuation) await continuation;
            PatchHelper.Log("[QuickRestart] Reload triggered via Continue path");
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"[QuickRestart] ReloadCurrentRunAsync failed: {ex}");
        }
        finally { _reloading = false; }
    }
}
