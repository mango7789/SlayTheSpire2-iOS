using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using STS2Mobile.Platform;

namespace STS2Mobile.GameHost;

/// <summary>
/// Places every landscape <c>NBackButton</c> and <c>NConfirmButton</c> by updating its
/// <c>_showPos</c> and <c>_hidePos</c> fields so the button slides straight into place on
/// <c>OnEnable</c> / <c>OnDisable</c> instead of sliding to desktop coordinates and jumping.
/// </summary>
internal sealed class LandscapeCornerButtons
{
    public const string ConfirmButtonTypeName = "MegaCrit.Sts2.Core.Nodes.CommonUi.NConfirmButton";
    private const BindingFlags InstAll = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const double SlideDuration = 0.35;
    private const float DefaultButtonHeight = 110f;
    private const float BottomAlignMargin = 18f;

    private sealed class ButtonState(Vector2 gameShow, Vector2 gameHide)
    {
        public Vector2 GameShow = gameShow;
        public Vector2 GameHide = gameHide;
        public Vector2 AppliedShow = gameShow;
        public Vector2 AppliedHide = gameHide;
        public bool HasApplied;
        public ulong TweenId;
        public float TweenTargetX;
        public ulong TweenStartTicks;
    }

    private readonly HashSet<ulong> _buttons = new();
    private readonly HashSet<ulong> _wiredReady = new();
    private readonly Dictionary<ulong, ButtonState> _states = new();
    private readonly HashSet<ulong> _hitTargets = new();
    private readonly HashSet<ulong> _hitHolders = new();

    public bool Track(Node node, Window? root)
    {
        if (node is not Control control) return false;
        string? fullName = control.GetType().FullName;
        if (fullName is not (PortraitBetweenLayout.BackButtonTypeName or ConfirmButtonTypeName)) return false;

        ulong id = control.GetInstanceId();
        _buttons.Add(id);

        if (_wiredReady.Add(id))
        {
            // Sync right after the button's _Ready computes desktop _showPos/_hidePos and before
            // the parent screen calls Enable(), so the opening slide starts at the final Y and X.
            control.Connect(Node.SignalName.Ready, Callable.From(() =>
            {
                if (SafeAreaCanvas.IsPortrait || !GodotObject.IsInstanceValid(control) || !control.IsInsideTree()) return;
                Window? w = root != null && GodotObject.IsInstanceValid(root) ? root : control.GetWindow();
                if (w == null) return;
                if (control.GetType().Name == "NBackButton")
                {
                    // Centre the glyph in the solid area, excluding the banner's notch.
                    if (control.GetNodeOrNull<Control>("Image/Icon") is { } glyph)
                        glyph.Position -= new Vector2(12, 0);
                    // The clickable root retains its original size, hover and slide.
                    foreach (var name in new[] { "Shadow", "Image", "Outline" })
                        if (control.GetNodeOrNull<Control>(name) is { } art)
                        {
                            art.PivotOffset = control.Size / 2 - art.Position;
                            art.Scale = Vector2.One * 0.70f;
                        }
                }
                SyncButton(control, LandscapeSafeArea.Measure(w), initialReady: true);
            }), (uint)GodotObject.ConnectFlags.OneShot);
        }
        return true;
    }

    public void Apply(Window root) => SyncAll(root);

    public void OnProcessFrame(Window root) => SyncAll(root);

    public void OnFramePreDraw(Window root) => SyncAll(root);

    private void SyncAll(Window root)
    {
        if (_buttons.Count == 0) return;
        LandscapeSafeBounds safe = LandscapeSafeArea.Measure(root);
        foreach (ulong id in _buttons)
        {
            if (GodotObject.InstanceFromId(id) is not Control button || !GodotObject.IsInstanceValid(button) || !button.IsInsideTree())
                continue;
            if (!button.IsNodeReady()) continue;
            SyncButton(button, safe, initialReady: false);
        }
    }

    private void SyncButton(Control button, LandscapeSafeBounds safe, bool initialReady)
    {
        Type type = button.GetType();
        if (type.GetField("_showPos", InstAll)?.GetValue(button) is not Vector2 currentShow ||
            type.GetField("_hidePos", InstAll)?.GetValue(button) is not Vector2 currentHide)
            return;

        ulong id = button.GetInstanceId();
        bool rightEdge = type.FullName == ConfirmButtonTypeName;
        bool freshGameValues = !_states.TryGetValue(id, out ButtonState? state) ||
            currentShow.DistanceSquaredTo(state.AppliedShow) > 0.25f ||
            currentHide.DistanceSquaredTo(state.AppliedHide) > 0.25f;

        if (state == null)
        {
            state = new ButtonState(currentShow, currentHide);
            _states[id] = state;
        }
        else if (freshGameValues)
        {
            // OnWindowChange replaces both slide endpoints with desktop coordinates.
            state.GameShow = currentShow;
            state.GameHide = currentHide;
            state.HasApplied = false;
            state.TweenId = 0;
        }

        float? targetBottomY = TargetBottomY(button, safe);
        if (safe.IsDesktopSized && targetBottomY == null)
        {
            RestoreSingle(button, id, state, rightEdge);
            return;
        }

        // Convert stored desktop values into canvas space when a confirm button sits in an offset parent.
        Vector2 parentOrigin = rightEdge && button.GetParent() is Control p ? p.GlobalPosition : Vector2.Zero;
        Vector2 gameShowCanvas = rightEdge ? state.GameShow + parentOrigin : state.GameShow;
        Vector2 gameHideCanvas = rightEdge ? state.GameHide + parentOrigin : state.GameHide;
        bool handConfirm = rightEdge && button.Name == "SelectModeConfirmButton";
        bool characterConfirm = rightEdge && button.GetParent()?.GetType().FullName is
            PortraitMenuLayout.CharacterSelectTypeName or PortraitMenuLayout.BlitzTypeName or PortraitMenuLayout.DreadTypeName;
        if ((handConfirm || characterConfirm) && type.GetField("_posOffset", InstAll)?.GetValue(button) is Vector2 offset)
        {
            // A resize can reach the button before the game root has its new size.
            Vector2 show = new Vector2(safe.CanvasWidth, safe.CanvasHeight) - offset;
            gameHideCanvas.X += show.X - gameShowCanvas.X;
            gameShowCanvas = show;
        }
        if (handConfirm) gameHideCanvas.X = safe.CanvasWidth + button.Size.X;

        float btnHeight = button.Size.Y > 1f ? button.Size.Y : DefaultButtonHeight;
        LandscapeCornerButtonPlacement placed = LandscapeLayoutMath.ComputeCornerButtonPlacement(
            gameShowCanvas.X,
            gameShowCanvas.Y,
            gameHideCanvas.X,
            btnHeight,
            rightEdge,
            safe,
            targetBottomY);

        Vector2 targetShow = new(placed.ShowX, placed.ShowY);
        Vector2 targetHide = new(placed.HideX, placed.ShowY);
        if (!rightEdge && button.GetParent()?.GetType().Name == "NCardLibrary")
            targetShow.X = safe.Left + 108;
        if (rightEdge)
        {
            targetShow -= parentOrigin;
            targetHide -= parentOrigin;
        }

        bool hadAppliedBefore = state.HasApplied && !freshGameValues;
        bool targetsChanged = !hadAppliedBefore ||
            state.AppliedShow.DistanceSquaredTo(targetShow) > 0.25f ||
            state.AppliedHide.DistanceSquaredTo(targetHide) > 0.25f;

        if (targetsChanged || currentShow.DistanceSquaredTo(targetShow) > 0.25f || currentHide.DistanceSquaredTo(targetHide) > 0.25f)
        {
            type.GetField("_showPos", InstAll)?.SetValue(button, targetShow);
            type.GetField("_hidePos", InstAll)?.SetValue(button, targetHide);
            state.AppliedShow = targetShow;
            state.AppliedHide = targetHide;
        }

        bool gameEnabled = IsButtonEnabled(button);
        bool enabled = gameEnabled;
        if (enabled && handConfirm && button.GetParent() is Control hand)
            enabled = hand.GetType().GetProperty("CurrentMode", InstAll)?.GetValue(hand)?.ToString() != "Play";
        if (enabled && button.IsVisibleInTree())
            LandscapeSafeArea.EnsureHitPad(button, safe.TouchTarget, safe.TouchTarget, _hitTargets, _hitHolders, bottomLimit: safe.Bottom);
        else if (_hitTargets.Remove(id))
            PhoneHitArea.Remove(button);

        Vector2 expected = enabled ? targetShow : targetHide;
        Vector2 currentPos = rightEdge ? button.Position : button.GlobalPosition;
        FieldInfo? moveTweenField = type.GetField("_moveTween", InstAll);
        Tween? moveTween = moveTweenField?.GetValue(button) as Tween;
        bool running = moveTween != null && moveTween.IsValid() && moveTween.IsRunning();

        if (initialReady && !enabled)
        {
            // _Ready calls OnDisable(), starting a slide to the desktop position.
            if (running)
            {
                moveTween!.Kill();
                moveTweenField?.SetValue(button, null);
            }
            SetPos(button, rightEdge, targetHide);
            state.TweenId = 0;
            state.HasApplied = true;
            return;
        }

        if (running)
        {
            ulong tweenId = moveTween!.GetInstanceId();
            ulong now = Time.GetTicksMsec();
            bool sameTween = state.TweenId == tweenId;
            float tweenTargetX = sameTween ? state.TweenTargetX : (gameEnabled ? currentShow : currentHide).X;

            // Restarting the slide for a vertical correction would reset the horizontal easing each frame.
            if (MathF.Abs(currentPos.Y - expected.Y) > 0.5f)
                SetPos(button, rightEdge, new Vector2(currentPos.X, expected.Y));

            if (MathF.Abs(tweenTargetX - expected.X) > 0.5f)
            {
                ulong startTicks = sameTween ? state.TweenStartTicks : now;
                double elapsed = Math.Max(0.0, (now - startTicks) / 1000.0);
                double remaining = sameTween ? Math.Clamp(SlideDuration - elapsed, 0.08, SlideDuration) : SlideDuration;

                moveTween.Kill();
                Tween retargeted = button.CreateTween();
                retargeted.TweenProperty(button, rightEdge ? "position" : "global_position", expected, remaining)
                    .SetEase(Tween.EaseType.Out)
                    .SetTrans(enabled ? Tween.TransitionType.Back : Tween.TransitionType.Expo);
                moveTweenField?.SetValue(button, retargeted);

                state.TweenId = retargeted.GetInstanceId();
                state.TweenTargetX = expected.X;
                state.TweenStartTicks = startTicks;
            }
            else if (!sameTween)
            {
                state.TweenId = tweenId;
                state.TweenTargetX = expected.X;
                state.TweenStartTicks = now;
            }
        }
        else
        {
            state.TweenId = 0;
            if (currentPos.DistanceSquaredTo(expected) > 0.5f)
                SetPos(button, rightEdge, expected);
        }

        state.HasApplied = true;
    }

    private void RestoreSingle(Control button, ulong id, ButtonState state, bool rightEdge)
    {
        if (_hitTargets.Remove(id))
            PhoneHitArea.Remove(button);
        if (!state.HasApplied) return;

        Type type = button.GetType();
        type.GetField("_showPos", InstAll)?.SetValue(button, state.GameShow);
        type.GetField("_hidePos", InstAll)?.SetValue(button, state.GameHide);
        state.AppliedShow = state.GameShow;
        state.AppliedHide = state.GameHide;
        state.HasApplied = false;
        state.TweenId = 0;

        if (type.GetField("_moveTween", InstAll)?.GetValue(button) is not Tween tw || !tw.IsValid() || !tw.IsRunning())
        {
            Vector2 target = IsButtonEnabled(button) ? state.GameShow : state.GameHide;
            SetPos(button, rightEdge, target);
        }
    }

    public void Restore()
    {
        LandscapeSafeArea.RemoveHitPads(_hitTargets, _hitHolders);
        foreach ((ulong id, ButtonState state) in _states)
        {
            if (GodotObject.InstanceFromId(id) is not Control button || !GodotObject.IsInstanceValid(button)) continue;
            bool rightEdge = button.GetType().FullName == ConfirmButtonTypeName;
            RestoreSingle(button, id, state, rightEdge);
        }
        _states.Clear();
    }

    public void Detach()
    {
        Restore();
        _buttons.Clear();
        _wiredReady.Clear();
    }

    public void PruneDead()
    {
        _buttons.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        _wiredReady.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        _hitTargets.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        _hitHolders.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        foreach (ulong id in _states.Keys.Where(k => !GodotObject.IsInstanceIdValid(k)).ToList())
            _states.Remove(id);
    }

    private static float? TargetBottomY(Control button, LandscapeSafeBounds safe)
    {
        for (Node? cur = button.GetParent(); cur != null; cur = cur.GetParent())
        {
            if (cur is not Control ancestor) continue;
            if (ancestor.GetType().Name is "NDeckViewScreen" or "NCardPileScreen")
                return safe.Bottom;
            if (ancestor.GetType().Name is "NCardLibrary" or "NBestiary" or "NStatsScreen" or
                "NRunHistory" or "NRelicCollection" or "NPotionLab" or "NCompendiumSubmenu" or "NProfileScreen")
                return safe.Bottom - BottomAlignMargin;
            string? fullName = ancestor.GetType().FullName;
            if (safe.IsDesktopSized && button.GetType().FullName == PortraitBetweenLayout.BackButtonTypeName &&
                fullName is PortraitSubmenuLayout.CustomRunTypeName or PortraitSubmenuLayout.CardLibraryTypeName)
                return safe.Bottom - BottomAlignMargin;
            if (fullName is PortraitMenuLayout.CharacterSelectTypeName or PortraitMenuLayout.BlitzTypeName or PortraitMenuLayout.DreadTypeName)
                return safe.IsDesktopSized ? null : safe.Bottom - BottomAlignMargin;
            if (fullName is PortraitMenuLayout.SingleplayerTypeName or PortraitMenuLayout.MultiplayerHostTypeName)
                return ModeSubmenuNeedsBottomBack(ancestor, safe) ? safe.Bottom - BottomAlignMargin : null;
        }
        return null;
    }

    private static bool ModeSubmenuNeedsBottomBack(Control screen, LandscapeSafeBounds safe)
    {
        Control? row = screen.GetNodeOrNull<Control>("ButtonContainer") ?? screen.GetNodeOrNull<Control>(LandscapeMenuLayout.ModeRowName);
        List<Control> buttons = row != null
            ? row.GetChildren().OfType<Control>().Where(c => c.Visible && c.HasNode("Description")).ToList()
            : screen.GetChildren().OfType<Control>().Where(c => c.Visible && c.HasNode("Description")).ToList();
        int count = buttons.Count > 0 ? buttons.Count : 4;
        float rawW = count * 362f;
        float rawH = 705f;
        if (row != null && buttons.Count > 0)
        {
            Vector2 contentMin = row.GetCombinedMinimumSize();
            float spanW = buttons.Max(b => b.Position.X + b.Size.X) - buttons.Min(b => b.Position.X);
            float spanH = buttons.Max(b => b.Position.Y + b.Size.Y) - buttons.Min(b => b.Position.Y);
            if (Math.Max(contentMin.X, spanW) > 1f) rawW = Math.Max(contentMin.X, spanW);
            if (Math.Max(contentMin.Y, spanH) > 1f) rawH = Math.Max(contentMin.Y, spanH);
        }
        LandscapeModeSubmenuMetrics m = LandscapeLayoutMath.ComputeModeSubmenuLayout(safe, rawW, rawH, leftReserve: 220f);
        return m.VisualLeft < safe.Left + 220f - 0.5f;
    }

    private static bool IsButtonEnabled(Control button)
    {
        PropertyInfo? prop = button.GetType().GetProperty("IsEnabled", InstAll);
        return prop == null || prop.GetValue(button) is true;
    }

    private static void SetPos(Control button, bool local, Vector2 pos)
    {
        if (local) button.Position = pos;
        else button.GlobalPosition = pos;
    }
}
