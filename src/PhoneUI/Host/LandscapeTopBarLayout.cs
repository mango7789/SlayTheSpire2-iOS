using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using STS2Mobile.Platform;

namespace STS2Mobile.GameHost;

/// <summary>
/// Phone-sized landscape layout for <c>NTopBar</c> (including inline potions and Safe Area / Full Screen notch clearance)
/// and <c>NRelicInventory</c>. Captures desktop snapshots before modifying controls so switching to Portrait Mode restores
/// the exact desktop baseline first.
/// </summary>
internal sealed class LandscapeTopBarLayout
{
    public const string TopBarTypeName = "MegaCrit.Sts2.Core.Nodes.CommonUi.NTopBar";
    public const string RelicInventoryTypeName = "MegaCrit.Sts2.Core.Nodes.Relics.NRelicInventory";
    private const string PotionTypeName = "MegaCrit.Sts2.Core.Nodes.Potions.NPotion";
    private const float HiddenTop = -240f;
    private const float DesktopHiddenTop = -100f;
    private const float DesktopRelicSize = 68f;
    private const int DesktopTopBarNumberFontSize = 32;
    private const int PhoneTopBarNumberFontSize = 34;
    private const float TopBarIconWidth = 48f;
    private const float AscensionBadgeSize = 48f;
    private const float AscensionBadgeGap = 6f;

    private readonly Dictionary<ulong, PortraitControlSnapshot> _snapshots = new();
    private readonly Dictionary<ulong, (bool HadOverride, int Size)> _fontSizes = new();
    private readonly Dictionary<ulong, (bool HadOverride, int Size)[]> _richFontSizes = new();
    private readonly Dictionary<ulong, (int Min, int Max)> _fontLimits = new();
    private readonly Dictionary<ulong, Vector2> _relicOriginalPos = new();
    private readonly HashSet<ulong> _hitTargets = new();
    private readonly HashSet<ulong> _hitHolders = new();
    private readonly HashSet<ulong> _wiredPotionHolders = new();
    private readonly HashSet<ulong> _wiredInventories = new();
    private ulong _topBarId;
    private ulong _relicsId;
    private ulong _releaseInfoId;
    private bool _desktopSized;
    private float _hiddenTop = HiddenTop;
    private float _relicTop;
    private double _topSlideTime = -1;
    private double _relicSlideTime = -1;
    private float _relicRightSpace;
    private float _rowTop;
    private float _rowPitch = LandscapeLayoutMath.MinTarget;
    private float _relicPitch = LandscapeLayoutMath.RelicPitch;
    private Action? _onQueueApply;

    public void SetQueueApply(Action queueApply) => _onQueueApply = queueApply;

    public void Track(Node node)
    {
        if (node is not Control control) return;
        string? fullName = control.GetType().FullName;
        if (fullName == TopBarTypeName) _topBarId = control.GetInstanceId();
        else if (fullName == RelicInventoryTypeName) _relicsId = control.GetInstanceId();
        else if (control is Label && control.Name == "ReleaseInfo") _releaseInfoId = control.GetInstanceId();
    }

    public void Apply(Window root, float legendSpace)
    {
        LandscapeSafeBounds safe = LandscapeSafeArea.Measure(root);
        LandscapeTopBarMetrics defaults = LandscapeLayoutMath.ComputeTopBar(safe, potionCount: 3, hasTimer: false);
        _relicRightSpace = 0;
        _rowTop = defaults.RelicTopY;
        _rowPitch = safe.TouchTarget;
        _relicPitch = defaults.RelicSize + LandscapeLayoutMath.RelicGap;
        _desktopSized = safe.IsDesktopSized;
        _hiddenTop = _desktopSized ? DesktopHiddenTop : HiddenTop;
        if (_desktopSized)
        {
            float versionWidth = _releaseInfoId != 0 && GodotObject.InstanceFromId(_releaseInfoId) is Label version && version.IsVisibleInTree()
                ? version.Size.X + 24f : 0f;
            _rowTop = _rowPitch = defaults.BarHeight;
            _relicPitch = Math.Max(DesktopRelicSize, safe.TouchTarget);
            _relicRightSpace = versionWidth;
            if (_topBarId != 0 && GodotObject.InstanceFromId(_topBarId) is Control bar && bar.IsInsideTree() &&
                bar.GetNodeOrNull<HBoxContainer>("LeftAlignedStuff") is { } left &&
                bar.GetNodeOrNull<HBoxContainer>("RightAlignedStuff") is { } right)
            {
                if (bar.GetNodeOrNull<Control>("%TopBarPortraitTip") is { } portrait)
                    LandscapeSafeArea.EnsureHitPad(portrait, safe.TouchTarget, safe.TouchTarget, _hitTargets, _hitHolders,
                        clampTopToZero: true, bottomLimit: _rowTop);
                if (left.GetNodeOrNull<Control>("RoomIcons") is { Visible: true } rooms)
                    PadDesktopRow(rooms, [bar.GetNode<Control>("%RoomIcon"), bar.GetNode<Control>("%FloorIcon"),
                        bar.GetNode<Control>("%BossIcon")], safe.TouchTarget);
                if (bar.GetNodeOrNull<HBoxContainer>("%PotionContainer/MarginContainer/PotionHolders") is { } slots)
                    PadDesktopRow(slots, slots.GetChildren().OfType<Control>(), safe.TouchTarget);
                LayoutRows(bar, left, right, safe, defaults, 0);
            }
            if (_relicRightSpace > versionWidth) _hiddenTop = -RightEdgeBottom;
            if (_relicsId != 0 && GodotObject.InstanceFromId(_relicsId) is FlowContainer inventory && inventory.IsInsideTree())
                LayoutDesktopRelics(inventory, safe, versionWidth);
            return;
        }
        Control? save = null;
        if (_topBarId != 0 && GodotObject.InstanceFromId(_topBarId) is Control topBar &&
            GodotObject.IsInstanceValid(topBar) && topBar.IsInsideTree())
        {
            save = LayoutTopBar(topBar, safe);
            float besidePill = LandscapeLayoutMath.ComputeMapLegend(safe, LandscapeLayoutMath.TopBarHeight, 340f, 454f).PillWidth
                + LandscapeLayoutMath.TopBarGroupGap;
            if (save != null && legendSpace >= besidePill + _relicRightSpace)
            {
                // The drawer already reserves the space to the left of its button.
                save.Position -= new Vector2(besidePill, 0f);
                _relicRightSpace = 0f;
            }
        }
        if (_relicsId != 0 && GodotObject.InstanceFromId(_relicsId) is FlowContainer relics &&
            GodotObject.IsInstanceValid(relics) && relics.IsInsideTree())
        {
            LayoutRelicInventory(relics, safe, legendSpace, save);
        }
        _hiddenTop = Math.Min(_hiddenTop, -RightEdgeBottom);
    }

    public void OnFramePreDraw()
    {
        if (!_desktopSized && _snapshots.Count == 0) return;
        if (_topBarId != 0 && GodotObject.InstanceFromId(_topBarId) is Control topBar &&
            GodotObject.IsInstanceValid(topBar) && topBar.IsInsideTree())
            SlideOut(topBar, "_hideTween", DesktopHiddenTop, _hiddenTop, ref _topSlideTime);
        if (_relicsId != 0 && GodotObject.InstanceFromId(_relicsId) is FlowContainer relics &&
            GodotObject.IsInstanceValid(relics) && relics.IsInsideTree())
        {
            int rows = relics.GetLineCount();
            float rowsHeight = DesktopRelicSize * rows;
            float end = _relicTop - rowsHeight - 90f;
            float hidden = -(_desktopSized ? _relicPitch * rows : relics.Size.Y) - 12f;
            SlideOut(relics, "_curTween", end, hidden, ref _relicSlideTime);
        }
    }

    private static void SlideOut(Control control, string field, float gameEnd, float hidden, ref double previous)
    {
        if (control.FocusBehaviorRecursive != Control.FocusBehaviorRecursiveEnum.Disabled)
        {
            previous = -1;
            return;
        }
        if (control.Position.Y <= hidden) return;
        float y = hidden;
        if (control.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(control) is Tween tween &&
            tween.IsValid() && tween.IsRunning())
        {
            // The native cubic slide stops short of the taller phone rows. Add its missing travel once per tween tick.
            double elapsed = tween.GetTotalElapsedTime();
            if (elapsed == previous) return;
            previous = elapsed;
            float remaining = 1f - Math.Clamp((float)elapsed / 0.25f, 0f, 1f);
            float progress = 1f - remaining * remaining * remaining;
            y = control.Position.Y + Math.Min(0f, hidden - gameEnd) * progress;
        }
        control.Position = new Vector2(control.Position.X, y);
    }

    public float RightEdgeBottom => _relicRightSpace > 0
        ? _rowTop + _rowPitch : _rowTop;

    public float CurrentRelicsBottomY()
    {
        if (_relicsId != 0 && GodotObject.InstanceFromId(_relicsId) is FlowContainer relics &&
            GodotObject.IsInstanceValid(relics) && relics.IsInsideTree() && relics.IsVisibleInTree())
        {
            float bottom = RightEdgeBottom;
            foreach (Node child in relics.GetChildren())
            {
                if (child is Control holder && holder.IsVisibleInTree() && !holder.IsQueuedForDeletion())
                    bottom = Math.Max(bottom, holder.GetGlobalRect().End.Y);
            }
            return bottom;
        }
        return Math.Max(RightEdgeBottom, _rowTop + _relicPitch);
    }

    public void Restore()
    {
        _desktopSized = false;
        _topSlideTime = _relicSlideTime = -1;
        LandscapeSafeArea.RemoveHitPads(_hitTargets, _hitHolders);
        LandscapeSafeArea.RestoreFontSizes(_fontSizes);
        LandscapeSafeArea.RestoreRichFontSizes(_richFontSizes);
        LandscapeSafeArea.RestoreFontLimits(_fontLimits);

        foreach ((ulong id, PortraitControlSnapshot snap) in _snapshots)
            if (GodotObject.InstanceFromId(id) is Control control && GodotObject.IsInstanceValid(control))
                snap.Restore(control);
        _snapshots.Clear();

        if (_topBarId != 0 && GodotObject.InstanceFromId(_topBarId) is Control topBar && GodotObject.IsInstanceValid(topBar))
        {
            RunTopBar.Restore(topBar);
            if (topBar.GetNodeOrNull<HBoxContainer>("%PotionContainer/MarginContainer/PotionHolders") is { } holdersBox)
            {
                foreach (Node child in holdersBox.GetChildren())
                {
                    if (child is not Control holder) continue;
                    holder.CustomMinimumSize = new Vector2(60f, 60f);
                    ScaleChildPotions(holder, 0.9f);
                }
            }
        }

        if (_relicsId != 0 && GodotObject.InstanceFromId(_relicsId) is FlowContainer relics && GodotObject.IsInstanceValid(relics))
        {
            if (_relicOriginalPos.TryGetValue(_relicsId, out Vector2 origPos))
            {
                SetRelicOriginalPos(relics, origPos);
                if (relics.Position.Y >= 0f) relics.Position = origPos;
            }
            foreach (Control holder in GetRelicHolders(relics))
            {
                holder.CustomMinimumSize = new Vector2(DesktopRelicSize, DesktopRelicSize);
                if ((holder.GetNodeOrNull<Control>("%Relic") ?? holder.GetNodeOrNull<Control>("Relic")) is { } relicNode)
                {
                    relicNode.PivotOffset = Vector2.Zero;
                    relicNode.Scale = Vector2.One;
                }
            }
        }
        _relicOriginalPos.Clear();
    }

    public void Detach()
    {
        Restore();
        _wiredPotionHolders.Clear();
        _wiredInventories.Clear();
        _topBarId = 0;
        _relicsId = 0;
        _releaseInfoId = 0;
    }

    public void PruneDead()
    {
        LandscapeSafeArea.PruneSnapshots(_snapshots);
        foreach (ulong id in _fontSizes.Keys.Where(k => !GodotObject.IsInstanceIdValid(k)).ToList()) _fontSizes.Remove(id);
        foreach (ulong id in _richFontSizes.Keys.Where(k => !GodotObject.IsInstanceIdValid(k)).ToList()) _richFontSizes.Remove(id);
        foreach (ulong id in _fontLimits.Keys.Where(k => !GodotObject.IsInstanceIdValid(k)).ToList()) _fontLimits.Remove(id);
        foreach (ulong id in _relicOriginalPos.Keys.Where(k => !GodotObject.IsInstanceIdValid(k)).ToList()) _relicOriginalPos.Remove(id);
        _hitTargets.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        _hitHolders.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        _wiredPotionHolders.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        _wiredInventories.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        if (_topBarId != 0 && !GodotObject.IsInstanceIdValid(_topBarId)) _topBarId = 0;
        if (_relicsId != 0 && !GodotObject.IsInstanceIdValid(_relicsId)) _relicsId = 0;
    }

    private Control? LayoutTopBar(Control topBar, LandscapeSafeBounds safe)
    {
        int potionCount = 3;
        if (topBar.GetNodeOrNull<HBoxContainer>("%PotionContainer/MarginContainer/PotionHolders") is { } holdersBox)
            potionCount = Math.Max(1, holdersBox.GetChildren().OfType<Control>().Count(c => !c.IsQueuedForDeletion()));
        bool hasTimer = topBar.GetNodeOrNull<Control>("%TimerContainer") is { Visible: true };
        LandscapeTopBarMetrics metrics = LandscapeLayoutMath.ComputeTopBar(safe, potionCount, hasTimer);
        int numberFontSize = LandscapeLayoutMath.ScaleForPhone(DesktopTopBarNumberFontSize, PhoneTopBarNumberFontSize, safe.PhoneScaleFactor);
        float buttonHitBottom = metrics.RelicTopY - 2f;
        float buttonHitHeight = Math.Min(safe.TouchTarget, Math.Max(metrics.BarHeight, buttonHitBottom));

        if (topBar.GetNodeOrNull<Control>("BgImage") is { } bgImage)
        {
            Capture(bgImage);
            bgImage.OffsetTop = -12f;
            bgImage.OffsetBottom = metrics.BgBottom;
        }

        HBoxContainer? rightBox = topBar.GetNodeOrNull<HBoxContainer>("RightAlignedStuff");
        if (rightBox != null)
        {
            Capture(rightBox);
            rightBox.AnchorLeft = 1f;
            rightBox.AnchorRight = 1f;
            rightBox.OffsetLeft = -(metrics.RightInset + metrics.RightWidth);
            rightBox.OffsetRight = -metrics.RightInset;
            rightBox.OffsetTop = 0f;
            rightBox.OffsetBottom = metrics.BarHeight;
            rightBox.AddThemeConstantOverride("separation", 4);

            foreach (string btnName in new[] { "%Map", "%Deck", "%PauseButton" })
            {
                if (topBar.GetNodeOrNull<Control>(btnName) is not { } btn) continue;
                Capture(btn);
                btn.CustomMinimumSize = new Vector2(metrics.ButtonWidth, metrics.BarHeight);
                if (btn.IsClass("MarginContainer"))
                {
                    // Keep the inner 64x64 icon box centred so the settings gear turns in place.
                    int spareX = (int)metrics.ButtonWidth - 64;
                    int spareY = (int)metrics.BarHeight - 64;
                    btn.AddThemeConstantOverride("margin_left", spareX / 2);
                    btn.AddThemeConstantOverride("margin_right", spareX - spareX / 2);
                    btn.AddThemeConstantOverride("margin_top", spareY / 2);
                    btn.AddThemeConstantOverride("margin_bottom", spareY - spareY / 2);
                }
                else if (btn.GetNodeOrNull<Control>("DeckCardCount") is { } deckCount)
                {
                    int orig = LandscapeSafeArea.OriginalFontSize(deckCount, _fontSizes);
                    float deckScale = LandscapeLayoutMath.ScaleForPhone(1.0f, 1.12f, safe.PhoneScaleFactor);
                    LandscapeSafeArea.SetFontSize(deckCount, (int)MathF.Round(orig * deckScale), _fontSizes);
                }
                LandscapeSafeArea.EnsureHitPad(btn, metrics.ButtonWidth, buttonHitHeight, _hitTargets, _hitHolders,
                    clampTopToZero: true, bottomLimit: buttonHitBottom);
            }
        }

        if (topBar.GetNodeOrNull<HBoxContainer>("LeftAlignedStuff") is { } leftBox)
        {
            Capture(leftBox);
            leftBox.AnchorLeft = 0f;
            leftBox.AnchorRight = 1f;
            leftBox.OffsetLeft = metrics.LeftOffset;
            leftBox.OffsetRight = -(metrics.RightInset + metrics.RightWidth + 12f);
            leftBox.OffsetTop = 0f;
            leftBox.OffsetBottom = metrics.BarHeight;
            leftBox.AddThemeConstantOverride("separation", 8);

            LayoutPortrait(topBar, leftBox, safe, buttonHitHeight, buttonHitBottom);

            if (topBar.GetNodeOrNull<Control>("%TopBarHp") is { } hpBox)
            {
                Capture(hpBox);
                hpBox.CustomMinimumSize = new Vector2(0f, metrics.BarHeight);
                hpBox.AddThemeConstantOverride("separation", 4);
                if (hpBox.GetNodeOrNull<Control>("HpIcon") is { } hpIcon)
                {
                    Capture(hpIcon);
                    hpIcon.CustomMinimumSize = new Vector2(TopBarIconWidth, metrics.BarHeight);
                }
                if (topBar.GetNodeOrNull<Control>("%HpLabel") is { } hpLabel)
                {
                    Capture(hpLabel);
                    hpLabel.CustomMinimumSize = new Vector2(0f, metrics.BarHeight);
                    LandscapeSafeArea.SetFontSize(hpLabel, numberFontSize, _fontSizes);
                }
                LandscapeSafeArea.EnsureHitPad(hpBox, 0f, buttonHitHeight, _hitTargets, _hitHolders,
                    clampTopToZero: true, bottomLimit: buttonHitBottom);
            }

            if (topBar.GetNodeOrNull<Control>("%TopBarGold") is { } goldBox)
            {
                Capture(goldBox);
                float goldWidth = Math.Min(safe.TouchTarget, 114f);
                goldBox.CustomMinimumSize = new Vector2(goldWidth, metrics.BarHeight);
                goldBox.AddThemeConstantOverride("separation", 4);
                if (goldBox.GetNodeOrNull<Control>("GoldIcon") is { } goldIcon)
                {
                    Capture(goldIcon);
                    goldIcon.CustomMinimumSize = new Vector2(TopBarIconWidth, metrics.BarHeight);
                }
                if (topBar.GetNodeOrNull<Control>("%GoldLabel") is { } goldLabel)
                {
                    Capture(goldLabel);
                    goldLabel.CustomMinimumSize = new Vector2(0f, metrics.BarHeight);
                    LandscapeSafeArea.SetFontSize(goldLabel, numberFontSize, _fontSizes);
                }
                LandscapeSafeArea.EnsureHitPad(goldBox, goldWidth, buttonHitHeight, _hitTargets, _hitHolders,
                    clampTopToZero: true, bottomLimit: buttonHitBottom);
            }

            LayoutPotions(topBar, safe, metrics, buttonHitHeight, buttonHitBottom);

            if (leftBox.GetNodeOrNull<Control>("RoomIcons") is { } roomIcons)
            {
                Capture(roomIcons);
                const int roomSep = 28;
                roomIcons.AddThemeConstantOverride("separation", roomSep);
                if (roomIcons.GetNodeOrNull<Control>("RoomIconResizer") is { } resizer)
                {
                    Capture(resizer);
                    resizer.AddThemeConstantOverride("margin_top", 0);
                }
                if (topBar.GetNodeOrNull<Control>("%RoomIcon") is { } room)
                {
                    Capture(room);
                    const float roomW = 90f;
                    room.CustomMinimumSize = new Vector2(roomW, metrics.BarHeight);
                    if (room.GetNodeOrNull<Control>("Icon") is { } icon)
                    {
                        Capture(icon);
                        icon.OffsetLeft = -30f;
                        icon.OffsetRight = 30f;
                    }
                    float hitW = Math.Min(safe.TouchTarget, roomW + roomSep - 4f);
                    LandscapeSafeArea.EnsureHitPad(room, hitW, buttonHitHeight, _hitTargets, _hitHolders,
                        clampTopToZero: true, bottomLimit: buttonHitBottom);
                }
                if (topBar.GetNodeOrNull<Control>("%FloorIcon") is { } floorIcon)
                {
                    Capture(floorIcon);
                    const float floorW = 92f;
                    floorIcon.CustomMinimumSize = new Vector2(floorW, metrics.BarHeight);
                    if (topBar.GetNodeOrNull<Control>("%FloorNumLabel") is { } floorLabel)
                    {
                        Capture(floorLabel);
                        LandscapeSafeArea.SetFontSize(floorLabel, numberFontSize, _fontSizes);
                    }
                    float hitW = Math.Min(safe.TouchTarget, floorW + roomSep - 4f);
                    LandscapeSafeArea.EnsureHitPad(floorIcon, hitW, buttonHitHeight, _hitTargets, _hitHolders,
                        clampTopToZero: true, bottomLimit: buttonHitBottom);
                }
                if (topBar.GetNodeOrNull<Control>("%BossIcon") is { } bossIcon)
                {
                    Capture(bossIcon);
                    const float bossW = 72f;
                    bossIcon.CustomMinimumSize = new Vector2(bossW, metrics.BarHeight);
                    int overhang = RunTopBar.FitBoss(bossIcon, 58, c => Capture(c));
                    bossIcon.AddThemeConstantOverride("margin_right", 6 + overhang);
                    float hitW = Math.Min(safe.TouchTarget, bossW + roomSep - 4f);
                    LandscapeSafeArea.EnsureHitPad(bossIcon, hitW, buttonHitHeight, _hitTargets, _hitHolders,
                        clampTopToZero: true, bottomLimit: buttonHitBottom);
                }
            }
            if (rightBox != null)
                return LayoutRows(topBar, leftBox, rightBox, safe, metrics, potionCount);
        }
        return null;
    }

    private void PadDesktopRow(Control row, IEnumerable<Control> buttons, float target)
    {
        float previous = 0f, gap = 0f;
        foreach (Control button in buttons)
        {
            if (!button.Visible || button.IsQueuedForDeletion()) continue;
            float side = Math.Max(0f, target - button.Size.X) * 0.5f;
            gap = Math.Max(gap, previous + side);
            previous = side;
            LandscapeSafeArea.EnsureHitPad(button, target, target, _hitTargets, _hitHolders);
        }
        var original = Capture(row);
        original.ThemeOnly = true;
        int separation = Math.Max(original.InitialSeparation, (int)Math.Ceiling(gap));
        if (row.GetThemeConstant("separation") != separation)
            row.AddThemeConstantOverride("separation", separation);
    }

    private Control? LayoutRows(Control bar, HBoxContainer left, HBoxContainer right, LandscapeSafeBounds safe,
        LandscapeTopBarMetrics metrics, int potionCount)
    {
        Control? tray = bar.GetNodeOrNull<Control>(RunTopBar.Tray) ?? left.GetNodeOrNull<Control>(RunTopBar.Tray);
        Control? save = bar.GetNodeOrNull<Control>("SaveIndicator") ?? right.GetNodeOrNull<Control>("SaveIndicator");
        Control? modifiers = bar.GetNodeOrNull<Control>("%Modifiers");
        float stopWidth = BlitzMapLayout.LandscapePitch(safe);
        int stops = bar.GetNodeOrNull<Control>("%BlitzMapPoints")?.GetChildCount() ?? 0;
        bool blitz = stops > 0;
        float rowPitch = Math.Max(_rowPitch, LandscapeLayoutMath.RelicPitch);

        // Measuring without the movable groups gives the same answer after a reparent or a resize.
        float room = safe.CanvasWidth - metrics.LeftOffset - metrics.RightInset - LandscapeLayoutMath.TopBarGroupGap
            - FixedWidth(left) - FixedWidth(right) - stops * stopWidth;
        float trayWidth = (tray?.GetCombinedMinimumSize().X ?? 0f) + left.GetThemeConstant("separation");
        float saveWidth = save is { Visible: true } ? save.GetCombinedMinimumSize().X + right.GetThemeConstant("separation") : 0f;
        bool beltBelow = trayWidth > room || (!safe.IsDesktopSized && potionCount >= (blitz ? 4 : 5));
        if (!beltBelow) room -= trayWidth;
        bool saveBelow = save is { Visible: true } && (saveWidth > room || (!safe.IsDesktopSized && !beltBelow && (blitz || potionCount >= 4)));
        if (!safe.IsDesktopSized && !saveBelow && save is { Visible: true })
        {
            right.OffsetLeft -= saveWidth;
            left.OffsetRight -= saveWidth;
        }

        if (beltBelow && tray != null) PlaceBelow(tray);
        else RunTopBar.RestoreTray(bar);
        if (saveBelow && save != null) PlaceBelow(save);
        else RunTopBar.RestoreSave(bar);

        if (modifiers == null || modifiers.GetChildCount() == 0)
            return saveBelow ? save : null;

        Capture(modifiers);
        if (modifiers.GetParent() != bar) modifiers.Reparent(bar, keepGlobalTransform: false);
        float minModifierWidth = safe.IsDesktopSized ? Math.Max(64f, safe.TouchTarget) : 64f;
        int count = modifiers.GetChildCount();
        room = safe.Width - _relicRightSpace;
        int rows = count * minModifierWidth > room - rowPitch ? 2 : 1;
        if (rows == 2 && (count + 1) / 2 * minModifierWidth > room - 32f)
        {
            NextRow();
            room = safe.Width;
        }
        float preferred = Math.Max(safe.Width * 0.5f, count * 96f);
        float available = Math.Min(preferred, room - (rows == 1 ? rowPitch : 32f));
        if (safe.IsDesktopSized) _rowPitch = rowPitch = Math.Max(rowPitch, rows * safe.TouchTarget);
        RunTopBar.FitModifiers(modifiers, available, rowPitch / rows, rows, c => Capture(c));
        modifiers.Position = new Vector2(safe.Right - _relicRightSpace - modifiers.Size.X - 16f, _rowTop);
        _relicRightSpace += modifiers.Size.X + LandscapeLayoutMath.TopBarGroupGap;
        return null;

        float FixedWidth(HBoxContainer box)
        {
            int gap = box.GetThemeConstant("separation");
            float width = 0f;
            foreach (Node child in box.GetChildren())
            {
                if (child is not Control { Visible: true } item || item == tray || item == save || item == modifiers) continue;
                width += item.GetCombinedMinimumSize().X + gap;
            }
            return Math.Max(0f, width - gap);
        }

        void NextRow()
        {
            _rowTop += rowPitch;
            _relicRightSpace = 0f;
        }

        void PlaceBelow(Control group)
        {
            Capture(group);
            if (group.GetParent() != bar) group.Reparent(bar, keepGlobalTransform: false);
            group.ResetSize();
            if (_relicRightSpace + group.Size.X > safe.Width - 32f) NextRow();
            float top = _rowTop + (rowPitch - group.Size.Y) * 0.5f;
            group.Position = new Vector2(safe.Right - _relicRightSpace - group.Size.X - 16f, top);
            _relicRightSpace += group.Size.X + LandscapeLayoutMath.TopBarGroupGap;
        }
    }

    /// <summary>
    /// Character portrait with the Ascension badge placed beside it instead of covering the face.
    /// Room for the badge is kept only while it shows.
    /// </summary>
    private void LayoutPortrait(
        Control topBar, Control leftBox, LandscapeSafeBounds safe, float hitHeight, float hitBottom)
    {
        if (topBar.GetNodeOrNull<Control>("%TopBarPortraitTip") is not { } portraitTip) return;
        float p = safe.PhoneScaleFactor;
        float portraitTipSize = MathF.Round(LandscapeLayoutMath.ScaleForPhone(72f, 80f, p));
        float faceScale = LandscapeLayoutMath.ScaleForPhone(1.0f, 1.14f, p);
        float badgeScale = LandscapeLayoutMath.ScaleForPhone(1.0f, 1.18f, p);

        Capture(portraitTip);
        portraitTip.CustomMinimumSize = new Vector2(portraitTipSize, portraitTipSize);
        LandscapeSafeArea.EnsureHitPad(portraitTip, Math.Min(safe.TouchTarget, portraitTipSize + 12f), hitHeight,
            _hitTargets, _hitHolders, clampTopToZero: true, bottomLimit: hitBottom);

        if (topBar.GetNodeOrNull<Control>("%TopBarPortrait") is { } face)
        {
            Capture(face);
            face.PivotOffset = face.Size * 0.5f;
            face.Scale = new Vector2(faceScale, faceScale);
        }

        float badgeRoom = 0f;
        if (topBar.GetNodeOrNull<Control>("%AscensionIcon") is { } badge)
        {
            Capture(badge);
            badge.AnchorLeft = 1f;
            badge.AnchorRight = 1f;
            badge.AnchorTop = 0.5f;
            badge.AnchorBottom = 0.5f;
            badge.OffsetLeft = AscensionBadgeGap;
            badge.OffsetRight = AscensionBadgeGap + AscensionBadgeSize;
            badge.OffsetTop = -AscensionBadgeSize * 0.5f;
            badge.OffsetBottom = AscensionBadgeSize * 0.5f;
            badge.PivotOffset = new Vector2(0f, AscensionBadgeSize * 0.5f);
            badge.Scale = new Vector2(badgeScale, badgeScale);
            if (badge.Visible) badgeRoom = AscensionBadgeGap + AscensionBadgeSize * badgeScale;
            if (topBar.GetNodeOrNull<Control>("%AscensionLabel") is { } level)
            {
                // Two digits at 11 pt would run past the game's number box, 28 units of the 48-unit badge.
                Capture(level);
                level.OffsetLeft = 2f;
                level.OffsetRight = -2f;
                LandscapeSafeArea.EnsureReadableLabel(level, _fontSizes, _richFontSizes, _fontLimits, safe.ReadableFontUnits);
            }
        }

        if (leftBox.GetNodeOrNull<Control>("PortraitContainer") is { } portraitContainer)
        {
            Capture(portraitContainer);
            portraitContainer.AddThemeConstantOverride("margin_left", 4);
            portraitContainer.AddThemeConstantOverride("margin_right", 10 + (int)MathF.Ceiling(badgeRoom));
            portraitContainer.AddThemeConstantOverride("margin_top", 6);
            portraitContainer.AddThemeConstantOverride("margin_bottom", 6);
        }
    }

    private void LayoutPotions(
        Control topBar, LandscapeSafeBounds safe, LandscapeTopBarMetrics metrics, float hitHeight, float hitBottom)
    {
        if (topBar.GetNodeOrNull<Control>("%PotionContainer") is { } potionContainer)
        {
            Capture(potionContainer);
            potionContainer.CustomMinimumSize = new Vector2(0f, metrics.BarHeight);
            potionContainer.AddThemeConstantOverride("margin_top", 2);
            potionContainer.AddThemeConstantOverride("margin_bottom", 2);
        }
        if (topBar.GetNodeOrNull<Control>("%PotionContainer/MarginContainer") is { } trayMargin)
        {
            Capture(trayMargin);
            trayMargin.AddThemeConstantOverride("margin_left", 6);
            trayMargin.AddThemeConstantOverride("margin_right", 6);
            trayMargin.AddThemeConstantOverride("margin_top", 0);
            trayMargin.AddThemeConstantOverride("margin_bottom", 0);
        }
        if (topBar.GetNodeOrNull<HBoxContainer>("%PotionContainer/MarginContainer/PotionHolders") is not { } holdersBox) return;
        Capture(holdersBox);
        float slot = metrics.PotionSlotSize;
        const int sep = 10;
        holdersBox.AddThemeConstantOverride("separation", sep);
        float hitW = Math.Min(safe.TouchTarget, slot + sep - 2f);
        foreach (Node child in holdersBox.GetChildren())
        {
            if (child is not Control holder || holder.IsQueuedForDeletion()) continue;
            Capture(holder);
            holder.CustomMinimumSize = new Vector2(slot, slot);
            holder.Size = new Vector2(slot, slot);
            WirePotionHolder(holder);
            if (holder.GetNodeOrNull<Control>("%EmptyIcon") is { } emptyIcon)
            {
                Capture(emptyIcon);
                emptyIcon.AnchorLeft = emptyIcon.AnchorRight = emptyIcon.AnchorTop = emptyIcon.AnchorBottom = 0.5f;
                emptyIcon.OffsetLeft = emptyIcon.OffsetTop = -30f;
                emptyIcon.OffsetRight = emptyIcon.OffsetBottom = 30f;
            }
            ScaleChildPotions(holder, metrics.PotionPictureScale);
            LandscapeSafeArea.EnsureHitPad(holder, hitW, hitHeight, _hitTargets, _hitHolders,
                clampTopToZero: true, bottomLimit: hitBottom);
        }
    }

    private void LayoutDesktopRelics(FlowContainer inventory, LandscapeSafeBounds safe, float versionWidth)
    {
        WireRelicInventorySignals(inventory);
        var original = Capture(inventory);
        SaveRelicOriginalPos(inventory);
        float left = safe.Left + 12f;
        float available = safe.Right - left - _relicRightSpace;
        var holders = GetRelicHolders(inventory);
        int gap = (int)(_relicPitch - DesktopRelicSize);
        bool below = _relicRightSpace > versionWidth && holders.Count * _relicPitch > available;
        _relicTop = (below ? RightEdgeBottom : _rowTop) + MathF.Ceiling(gap / 2f);
        if (gap > 0)
        {
            if (inventory.GetThemeConstant("h_separation") != gap) inventory.AddThemeConstantOverride("h_separation", gap);
            if (inventory.GetThemeConstant("v_separation") != gap) inventory.AddThemeConstantOverride("v_separation", gap);
            foreach (Control holder in holders)
                LandscapeSafeArea.EnsureHitPad(holder, _relicPitch, _relicPitch, _hitTargets, _hitHolders);
        }
        inventory.OffsetLeft = left;
        inventory.OffsetRight = below ? original.InitialOffsetRight : Math.Min(original.InitialOffsetRight, -_relicRightSpace);
        var home = new Vector2(left, _relicTop);
        SetRelicOriginalPos(inventory, home);
        if (inventory.Position.Y >= 0f) inventory.Position = home;
    }

    private void LayoutRelicInventory(FlowContainer inventory, LandscapeSafeBounds safe, float legendSpace, Control? save)
    {
        WireRelicInventorySignals(inventory);
        Capture(inventory);
        SaveRelicOriginalPos(inventory);

        LandscapeTopBarMetrics metrics = LandscapeLayoutMath.ComputeTopBar(safe, potionCount: 3, hasTimer: false);
        float relicPitch = metrics.RelicSize + LandscapeLayoutMath.RelicGap;
        inventory.AnchorLeft = 0f;
        inventory.AnchorRight = 1f;
        inventory.AnchorTop = 0f;
        inventory.AnchorBottom = 0f;
        var holders = GetRelicHolders(inventory);
        float reserved = Math.Max(legendSpace, _relicRightSpace);
        float left = metrics.RelicLeftOffset;
        inventory.OffsetLeft = left;
        float width = safe.CanvasWidth - left - metrics.RelicRightInset;
        int Rows(float available)
        {
            int columns = Math.Max(1, (int)(available / metrics.RelicSize));
            return (holders.Count + columns - 1) / columns;
        }
        float beside = reserved;
        bool fullWidth = beside > legendSpace &&
            (width - beside < metrics.RelicSize || Rows(width - beside) > Rows(width - legendSpace));
        float top = _rowTop + LandscapeLayoutMath.RelicGap * 0.5f;
        if (_releaseInfoId != 0 && GodotObject.InstanceFromId(_releaseInfoId) is Label version &&
            version.GetNodeOrNull<Label>("../DebugSeed") is { } seed && seed.IsVisibleInTree())
        {
            Rect2 label = seed.GetGlobalRect();
            float right = left + Math.Min(width - legendSpace, holders.Count * metrics.RelicSize);
            if (right > label.Position.X) top = Math.Max(top, label.End.Y);
        }
        if (fullWidth && save != null)
        {
            // A fading save message need not displace an entire row of relics.
            float belt = _relicRightSpace - save.Size.X - 2f * LandscapeLayoutMath.TopBarGroupGap;
            const float beltMargin = 18f;
            if (belt <= 0f)
            {
                save.Position = new Vector2(save.Position.X, top + Rows(width - legendSpace) * relicPitch);
                beside = legendSpace;
                fullWidth = false;
            }
            else if (legendSpace == 0f && save.Size.X <= belt + beltMargin && Rows(width - belt - beltMargin) == Rows(width))
            {
                beside = belt + beltMargin;
                save.Position = new Vector2(safe.Right - save.Size.X - 16f, _rowTop + Math.Max(safe.TouchTarget, relicPitch));
                fullWidth = false;
            }
            _hiddenTop = Math.Min(_hiddenTop, -save.Position.Y - save.Size.Y);
        }
        inventory.OffsetRight = -(metrics.RelicRightInset + (fullWidth ? legendSpace : beside));
        if (fullWidth) top += safe.TouchTarget;
        _relicTop = top;
        inventory.OffsetTop = top;
        inventory.OffsetBottom = top + 2f * relicPitch;
        // The game packs its relics edge to edge (h_separation 0), so each relic's touch area is its own square.
        inventory.AddThemeConstantOverride("h_separation", 0);
        inventory.AddThemeConstantOverride("v_separation", (int)LandscapeLayoutMath.RelicGap);

        var origin = new Vector2(left, top);
        SetRelicOriginalPos(inventory, origin);
        if (inventory.Position.Y >= 0f)
            inventory.Position = origin;

        float scale = metrics.RelicSize / DesktopRelicSize;
        foreach (Control holder in holders)
        {
            holder.CustomMinimumSize = new Vector2(metrics.RelicSize, metrics.RelicSize);
            if ((holder.GetNodeOrNull<Control>("%Relic") ?? holder.GetNodeOrNull<Control>("Relic")) is { } relicNode)
            {
                relicNode.PivotOffset = Vector2.Zero;
                relicNode.Scale = new Vector2(scale, scale);
            }
            LandscapeSafeArea.EnsureHitPad(holder, metrics.RelicSize, metrics.RelicSize, _hitTargets, _hitHolders, clampTopToZero: true,
                topLimit: top - LandscapeLayoutMath.RelicGap * 0.5f);
        }
    }

    private void WirePotionHolder(Control holder)
    {
        if (!_wiredPotionHolders.Add(holder.GetInstanceId())) return;
        holder.ChildOrderChanged += () => _onQueueApply?.Invoke();
    }

    private void WireRelicInventorySignals(FlowContainer inventory)
    {
        if (!_wiredInventories.Add(inventory.GetInstanceId())) return;
        inventory.ChildOrderChanged += () => _onQueueApply?.Invoke();
        if (inventory.HasSignal("RelicsChanged"))
            inventory.Connect("RelicsChanged", Callable.From(() => _onQueueApply?.Invoke()));
    }

    private static void ScaleChildPotions(Control holder, float scale)
    {
        var potionScale = new Vector2(scale, scale);
        holder.GetType().GetField("_potionScale", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(holder, potionScale);
        if (holder.GetNodeOrNull<Control>("%EmptyIcon") is { } emptyIcon)
        {
            emptyIcon.PivotOffset = new Vector2(30f, 30f);
            emptyIcon.Scale = potionScale;
        }
        foreach (Node child in holder.GetChildren())
        {
            if (child is Control control && control.GetType().FullName == PotionTypeName)
            {
                control.PivotOffset = new Vector2(30f, 30f);
                control.Scale = potionScale;
            }
        }
    }

    private static List<Control> GetRelicHolders(FlowContainer inventory)
    {
        var list = new List<Control>();
        foreach (Node child in inventory.GetChildren())
            if (child is Control control && !control.IsQueuedForDeletion() && control.Name != "PortraitRelicPager")
                list.Add(control);
        return list;
    }

    private void SaveRelicOriginalPos(FlowContainer inventory)
    {
        ulong id = inventory.GetInstanceId();
        if (_relicOriginalPos.ContainsKey(id)) return;
        if (inventory.GetType().GetField("_originalPos", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(inventory) is Vector2 pos)
            _relicOriginalPos[id] = pos;
    }

    private static void SetRelicOriginalPos(FlowContainer inventory, Vector2 pos) =>
        inventory.GetType().GetField("_originalPos", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(inventory, pos);

    private PortraitControlSnapshot Capture(Control control, bool captureVisible = false)
    {
        ulong id = control.GetInstanceId();
        if (_snapshots.TryGetValue(id, out PortraitControlSnapshot? existing)) return existing;
        var created = new PortraitControlSnapshot(control, captureVisible);
        _snapshots[id] = created;
        return created;
    }
}
