using System;
using Godot;
using STS2Mobile.Platform;

namespace STS2Mobile.GameHost;

internal sealed partial class LandscapeMenuLayout
{
    private void LayoutCustomRun(Control screen, LandscapeSafeBounds safe)
    {
        if (screen.GetNodeOrNull<Control>("RightContainer/HBoxContainer") is { } heading)
        {
            LiftAboveList(heading, 51f);
            if (heading.GetNodeOrNull<Control>("CustomRunRandomizeButton") is { } randomize)
            {
                LandscapeSafeArea.EnsureHitPad(randomize, safe.TouchTarget, safe.TouchTarget, _hitTargets, _hitHolders);
                Enlarge(randomize.GetNodeOrNull<RichTextLabel>("Label"));
            }
        }
        if (screen.GetNodeOrNull<Control>("RightContainer/ModifiersList") is { } modifiers)
        {
            // The scrollbar projects past the list towards Confirm.
            float right = Capture(modifiers).InitialOffsetRight - (safe.CanvasWidth - safe.Right);
            if (Math.Abs(modifiers.OffsetRight - right) > 0.5f) modifiers.OffsetRight = right;
        }
        if (!safe.IsDesktopSized || safe.TouchTarget > 56f)
            PortraitSubmenuLayout.LayoutModifierRows(screen, safe.TouchTarget, c => Capture(c), Enlarge);
        if (!safe.IsDesktopSized && screen.GetNodeOrNull<Label>("Disclaimer") is { } warning)
        {
            Place(warning, safe.CenterX, safe.Bottom - 76f, safe.Width - 64f, 68f);
            Enlarge(warning);
        }

        if (screen.GetNodeOrNull<Control>("LeftContainer") is not { } left) return;
        var seed = screen.GetNodeOrNull<LineEdit>("%SeedInput");
        bool solo = left.GetNodeOrNull<Control>("RemotePlayerContainer") is not { Visible: true } && seed is { Editable: true };
        var mode = left.GetNodeOrNull<Control>("HBoxContainer");
        var inputs = mode ?? left.GetNodeOrNull<Control>("SeedContainer");
        var modeAnchor = mode?.GetNodeOrNull<Control>("GameModeDropdownContainer");
        var difficulty = left.GetNodeOrNull<Control>("AscensionPanel");
        var characters = left.GetNodeOrNull<Control>("CharSelectButtons");
        var row = characters?.GetNodeOrNull<Control>("ButtonContainer");
        if (safe.IsDesktopSized)
        {
            if (inputs != null && inputs.Size.Y < safe.TouchTarget)
            {
                Capture(inputs);
                inputs.Size = new Vector2(inputs.Size.X, safe.TouchTarget);
            }
        }
        else if (solo)
        {
            // Multiplayer reserves the area below the title for other players.
            float center = left.GlobalPosition.X + left.Size.X / 2f;
            if (inputs != null) Place(inputs, center, 194f, mode == null ? 438f : 700f, safe.TouchTarget);
            if (difficulty != null) Place(difficulty, center, 370f, 634f, 117f);
            if (characters != null) Place(characters, center, 701f, 40f, 40f);
            if (row != null)
            {
                Capture(row);
                int spacing = Math.Max(16, (int)safe.TouchTarget - 100 + 5);
                if (row.GetThemeConstant("separation") != spacing) row.AddThemeConstantOverride("separation", spacing);
                foreach (Node child in row.GetChildren())
                    if (child is Control button && button.GetType().Name == "NCharacterSelectButton")
                        LandscapeSafeArea.EnsureHitPad(button, safe.TouchTarget, safe.TouchTarget, _hitTargets, _hitHolders);
            }
        }
        else
        {
            if (row != null && _snapshots.Remove(row.GetInstanceId(), out var original))
            {
                original.Restore(row);
                foreach (Node child in row.GetChildren())
                    if (child is Control button && _hitTargets.Remove(button.GetInstanceId())) PhoneHitArea.Remove(button);
                foreach (Control? part in new[] { inputs, modeAnchor, difficulty, characters })
                    if (part != null && _snapshots.Remove(part.GetInstanceId(), out var snapshot)) snapshot.Restore(part);
            }
            if (mode != null) LiftAboveList(mode, 64f);
        }
        if ((solo || safe.IsDesktopSized) && modeAnchor != null && modeAnchor.SizeFlagsVertical != Control.SizeFlags.ShrinkCenter)
        {
            Capture(modeAnchor);
            modeAnchor.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        }
        if (seed != null && !safe.IsDesktopSized) LandscapeSafeArea.SetFontSize(seed, (int)safe.ReadableFontUnits, _fontSizes);
        Enlarge(screen.GetNodeOrNull<Label>("%SeedLabel"));
        if (left.GetNodeOrNull<Control>("GameModeDropdown") is { } dropdown)
        {
            Enlarge(dropdown.GetNodeOrNull<Label>("Container/CurrentOption/Label"));
            LandscapeSafeArea.EnsureHitPad(dropdown, safe.TouchTarget, safe.TouchTarget, _hitTargets, _hitHolders);
            PortraitSubmenuLayout.LayoutCustomModes(dropdown, Math.Max(64f, safe.TouchTarget), c => Capture(c), Enlarge);
        }
        if (difficulty != null) PrepareAscensionPanel(difficulty, safe);

        void Enlarge(Control? label)
        {
            if (label != null)
                LandscapeSafeArea.EnsureReadableLabel(label, _fontSizes, _richFontSizes, _fontLimits, safe.ReadableFontUnits);
        }

        void Place(Control part, float x, float y, float width, float height)
        {
            Capture(part);
            Vector2 size = new(width, height);
            if (part.Size.DistanceSquaredTo(size) > 0.25f) part.Size = size;
            Vector2 position = new(x - width / 2f, y);
            if (part.GlobalPosition.DistanceSquaredTo(position) > 0.25f) part.GlobalPosition = position;
        }

        void LiftAboveList(Control row, float height)
        {
            PortraitControlSnapshot original = Capture(row);
            float shift = Math.Max(0f, safe.TouchTarget - height) / 2f;
            row.OffsetTop = original.InitialOffsetTop - shift;
            row.OffsetBottom = original.InitialOffsetBottom - shift;
        }
    }
}
