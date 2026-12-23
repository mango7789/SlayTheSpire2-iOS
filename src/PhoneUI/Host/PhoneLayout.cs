using Godot;
using STS2Mobile.Platform;
using System.Reflection;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

namespace STS2Mobile.GameHost;

// All controls use one window zoom. Phone-specific base sizes are in canvas units.
public sealed partial class PhoneLayout
{
    private readonly PhoneTouchScroll _touch = new();
    private readonly LandscapeCornerButtons _corners = new();
    private readonly HashSet<Control> _panels = new(), _proceed = new(), _tips = new();
    private readonly HashSet<Control> _deckCards = new();
    private Control? _caption;
    private readonly HashSet<Control> _timelineButtons = new();
    private readonly HashSet<ulong> _targets = new(), _holders = new();
    private readonly Dictionary<ulong, Vector2> _original = new();
    private SceneTree? _tree;
    private bool _dirty;
    private LandscapeSafeBounds _last;
    private const string Clipper = "ScrollContainer/Mask/Clipper";
    private const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    private static readonly FieldInfo? Owner = typeof(NHoverTipSet).GetField("_owner", Fields);
    private static readonly FieldInfo? Text = typeof(NHoverTipSet).GetField("_textHoverTipContainer", Fields);

    public void Attach(SceneTree tree)
    {
        _tree = tree;
        Refresh();
        tree.Root.SizeChanged += Refresh;
        tree.NodeAdded += Track;
        _touch.Attach(tree);
        RenderingServer.FramePreDraw += Layout;
    }

    public void Refresh()
    {
        if (_tree == null) return;
        var size = _tree.Root.Size;
        float density = Math.Max(1f, DisplayServer.ScreenGetScale());
        SafeAreaCanvas.Points = Math.Min(size.X, size.Y) / density;
        _dirty = true;
    }

    public void Detach()
    {
        if (_tree == null) return;
        _tree.Root.SizeChanged -= Refresh;
        _tree.NodeAdded -= Track;
        RenderingServer.FramePreDraw -= Layout;
        _touch.Detach();
        _corners.Detach();
        LandscapeSafeArea.RemoveHitPads(_targets, _holders);
        _tree = null;
    }

    private void Track(Node node)
    {
        if (node is not Control c || _tree == null) return;
        var name = c.GetType().Name;
        switch (name)
        {
            case "NBackButton": case "NConfirmButton":
                _corners.Track(c, _tree.Root);
                return;
            case "NScrollableContainer" when c.GetParent()?.GetType().Name == "NPatchNotesScreen":
                // Each page instantiates a fresh text control.
                FontSize(c.GetNodeOrNull<RichTextLabel>("Content/PatchText"), 25);
                return;
            case "NProceedButton": _proceed.Add(c); break;
            case "NCardHolderHitbox":
                if (c.GetParent()?.GetParent()?.GetParent()?.GetParent()?.GetType().Name
                    is not ("NDeckViewScreen" or "NCardPileScreen")) return;
                _deckCards.Add(c);
                break;
            case "NHoverTipSet": _tips.Add(c); break;
            case "NShareButton": case "NMapShareButton":
                Suppress(c);
                return;
            case "NBestiaryLayoutDefault": case "NActHistoryEntry": case "NDeckHistoryEntry":
            case "NRelicCollectionCategory": case "NStatEntry":
                _dirty = true;
                return;
            case "NDeckViewScreen": case "NCardPileScreen":
            case "NCardLibrary": case "NStatsScreen": case "NRelicCollection": case "NPotionLab":
            case "NBestiary": case "NRunHistory": case "NProfileScreen": case "NCompendiumSubmenu":
            case "NPatchNotesScreen": case "NInspectCardScreen":
            case "NSettingsScreen": case "NMainMenu": case "NTopBar":
            case "NMapScreen": case "NCombatUi": case "NRelicInventory":
            case "NCombatRoom": case "NTimelineTutorial":
                c.VisibilityChanged += Invalidate;
                _panels.Add(c);
                _dirty = true;
                break;
            default: return;
        }
        c.Connect(Node.SignalName.TreeExiting, Callable.From(() =>
        {
            if (_panels.Remove(c)) c.VisibilityChanged -= Invalidate;
            _proceed.Remove(c);
            _tips.Remove(c);
            _deckCards.Remove(c);
        }), (uint)GodotObject.ConnectFlags.OneShot);
    }

    private void Invalidate() => _dirty = true;

    private static void Suppress(Control control)
    {
        if (control.HasMeta("phone_hidden")) return;
        control.SetMeta("phone_hidden", true);
        control.MouseFilter = Control.MouseFilterEnum.Ignore;
        control.FocusMode = Control.FocusModeEnum.None;
        control.Hide();
        control.VisibilityChanged += () => { if (control.Visible) control.Hide(); };
    }

    private void Layout()
    {
        if (_tree == null) return;
        Window root = _tree.Root;
        var safe = LandscapeSafeArea.Measure(root);
        if (_dirty || safe != _last)
        {
            _dirty = false;
            _last = safe;
            _corners.PruneDead();
            foreach (Control c in _panels.ToArray())
            {
                if (!GodotObject.IsInstanceValid(c) || !c.IsInsideTree()) continue;
                if (!c.IsNodeReady()) { _dirty = true; continue; }
                switch (c.GetType().Name)
                {
                    case "NSettingsScreen": Settings(c, safe); break;
                    case "NTopBar": TopBar(c, safe); break;
                    case "NMainMenu": Menu(c, safe); break;
                    case "NPatchNotesScreen": LayoutNotesButton(c.GetNode<Control>("PatchNotesToggle"), safe); break;
                    case "NInspectCardScreen": InspectCard(c, safe); break;
                    case "NProfileScreen": Profiles(c, safe); break;
                    case "NCardLibrary": Library(c, safe); break;
                    case "NDeckViewScreen": case "NCardPileScreen": Deck(c, safe); break;
                    case "NStatsScreen": Statistics(c, safe); break;
                    case "NBestiary": Bestiary(c, safe); break;
                    case "NRunHistory": History(c, safe); break;
                    case "NRelicCollection": case "NPotionLab": Collection(c, safe); break;
                    case "NRelicInventory":
                        // Scale the whole flow, including counters and hit tests. Constrain
                        // its unscaled width so added relics wrap inside the safe area.
                        const float relicScale = 76f / 68f;
                        c.AddThemeConstantOverride("h_separation", 7);
                        c.PivotOffset = Vector2.Zero;
                        c.Scale = Vector2.One * relicScale;
                        c.OffsetLeft = safe.Left + 12;
                        c.Size = new((safe.Width - 24) / relicScale, c.Size.Y);
                        break;
                    case "NCombatRoom":
                        // Preserve the original clearance between HP bars and the
                        // bottom-anchored hand as the viewport gets shorter.
                        // Camera shake owns CombatSceneContainer.Position.
                        float lift = PhoneMetrics.StageShift(safe.CanvasHeight);
                        Shift(c, "CombatSceneContainer/AllyContainer", 0, lift);
                        Shift(c, "CombatSceneContainer/EnemyContainer", 0, lift);
                        break;
                    case "NCombatUi":
                        c.OffsetLeft = safe.Left;
                        c.OffsetRight = safe.Right - safe.CanvasWidth;
                        c.OffsetBottom = safe.Bottom - safe.CanvasHeight;
                        break;
                    case "NMapScreen":
                        Shift(c, "DrawingTools", safe.Left, Math.Min(0, safe.Bottom - safe.CanvasHeight + 28));
                        c.GetNodeOrNull<Control>("ShareButton")?.Hide();
                        c.GetNodeOrNull<Control>("ShareToast")?.Hide();
                        if (c.GetNodeOrNull<TextureRect>("MapLegend") is { } legend)
                        {
                            // Never resize one edge during the original slide-in.
                            legend.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
                            legend.StretchMode = TextureRect.StretchModeEnum.Scale;
                            legend.Size = new Vector2(PhoneMetrics.LegendWidth, PhoneMetrics.LegendHeight);
                            legend.Position = new Vector2(PhoneMetrics.LegendX(safe),
                                safe.CanvasHeight / 2 - 251);
                        }
                        break;
                    case "NTimelineTutorial":
                        if (c.GetNodeOrNull<Control>("%AcknowledgeButton") is { } ack)
                        {
                            if (_timelineButtons.Add(ack)) ack.TreeExiting += () => _timelineButtons.Remove(ack);
                            LandscapeSafeArea.EnsureHitPad(ack, safe.TouchTarget, safe.TouchTarget, _targets, _holders, bottomLimit: safe.Bottom);
                        }
                        break;
                }
            }
        }
        // The tutorial writes an absolute y=920 during its fade-in. Keep the
        // native animation and translate its visible endpoint into the safe area.
        foreach (var ack in _timelineButtons)
        {
            if (!ack.IsVisibleInTree() || ack.Modulate.A < 0.01f) continue;
            float y = PhoneMetrics.TimelineTop(safe);
            if (ack.Position.Y > y || (ack.Modulate.A >= 0.999f && ack.Position.Y != y))
                ack.Position = new Vector2(ack.Position.X, y);
        }
        PositionEditor(root);
        _corners.OnFramePreDraw(root);
        if (_caption != null && GodotObject.IsInstanceValid(_caption) && _caption.IsVisibleInTree())
        {
            var area = _caption.GetGlobalRect().Grow(10);
            bool obstructed = false;
            foreach (var card in _deckCards)
            {
                if (!card.IsVisibleInTree() || !card.GetGlobalRect().Intersects(area)) continue;
                obstructed = true;
                break;
            }
            var shade = _caption.Modulate;
            float opacity = Mathf.MoveToward(shade.A, obstructed ? 0 : 1, (float)root.GetProcessDeltaTime() * 9);
            if (opacity != shade.A) _caption.Modulate = new Color(shade, opacity);
        }
        foreach (var button in _proceed)
        {
            if (!button.IsVisibleInTree() || button.GetParent() is not CanvasItem parent ||
                ProceedButtonSlide.GameShowPos(button) is not { } show) continue;
            var transform = parent.GetGlobalTransformWithCanvas();
            var edge = transform * (show + button.Size);
            var shift = new Vector2(Math.Min(0, safe.Right - 12 - edge.X), Math.Min(0, safe.Bottom - 12 - edge.Y));
            if (shift != Vector2.Zero) ProceedButtonSlide.Step(button, show + transform.AffineInverse().BasisXform(shift),
                (float)button.GetProcessDeltaTime());
        }
        foreach (Control tip in _tips)
        {
            if (Owner?.GetValue(tip) is not Control owner || !GodotObject.IsInstanceValid(owner)) continue;
            // Focus returns when the button slides back under the last touch.
            // Do not synthesize a click or alter the game's turn state.
            if (owner is MegaCrit.Sts2.Core.Nodes.Combat.NEndTurnButton)
            {
                bool show = !(OperatingSystem.IsIOS() || PhoneTouchScroll.UsingTouch) || _touch.Holding(owner.GetGlobalRect());
                if (tip.Visible != show) tip.Visible = show;
                continue;
            }
            if (tip.IsVisibleInTree()) PlaceTip(tip, owner, safe);
        }
    }

    public static float LegendLeft(Window window) => PhoneMetrics.LegendX(LandscapeSafeArea.Measure(window));

    private static void InspectCard(Control root, LandscapeSafeBounds safe)
    {
        var upgrade = root.GetNode<Control>("Upgrade");
        var (center, scale, row) = PhoneMetrics.InspectCard(safe, upgrade.Size.Y);
        // Open tweens Card.Scale. Fit only its artwork, leaving the tickbox at UI size.
        root.GetNode<Control>("Card/CardContainer").Scale = Vector2.One * scale;
        foreach (var name in new[] { "Card", "HoverTipRect", "LeftArrow", "RightArrow" })
        {
            var child = root.GetNode<Control>(name);
            child.Position = new(child.Position.X, center - child.Size.Y / 2);
        }
        upgrade.Position = new((root.Size.X - upgrade.Size.X) / 2, row);
    }

    private void Shift(Control root, string path, float dx, float dy = 0)
    {
        if (root.GetNodeOrNull<Control>(path) is not { } node) return;
        ulong id = node.GetInstanceId();
        if (!_original.TryGetValue(id, out var home))
        {
            _original[id] = home = new(node.OffsetLeft, node.OffsetTop);
            node.TreeExiting += () => _original.Remove(id);
        }
        node.Position += home + new Vector2(dx, dy) - new Vector2(node.OffsetLeft, node.OffsetTop);
    }

    private static void TopBar(Control root, LandscapeSafeBounds safe)
    {
        if (root.GetNodeOrNull<Control>("BgImage") is { } bg)
        {
            bg.OffsetLeft = -Math.Max(1280, safe.CanvasWidth / 2 + 16);
            bg.OffsetRight = -bg.OffsetLeft;
        }
        if (root.GetNodeOrNull<HBoxContainer>("LeftAlignedStuff") is not { } left ||
            root.GetNodeOrNull<HBoxContainer>("RightAlignedStuff") is not { } right) return;
        // RoomIcons centers its contents in the remaining width. Extending
        // the trailing edge by 48 moves only this group 24 units right.
        left.OffsetLeft = safe.Left + 12;
        left.OffsetRight = safe.Right - 540 + 48;
        right.OffsetRight = safe.Right - safe.CanvasWidth - 12;
        right.OffsetLeft = right.OffsetRight - 520;
        int gap = Math.Clamp((int)((safe.Width - 1440) / 12), 8, 24);
        left.AddThemeConstantOverride("separation", gap);
        right.AddThemeConstantOverride("separation", Math.Min(gap, 10));
        // Use the actual text width for each value. Equal trailing padding
        // keeps the gap to the next item independent of the digit count.
        var valuePadding = new StyleBoxEmpty { ContentMarginRight = 16 };
        foreach (var path in new[] { "TopBarHp/HpLabel", "TopBarGold/GoldLabel" })
        {
            var value = left.GetNode<Label>(path);
            value.CustomMinimumSize = new(0, 80);
            value.AddThemeStyleboxOverride("normal", valuePadding);
        }
        right.GetNode<Label>("TimerContainer/TimerLabel").CustomMinimumSize = new(108, 80);

        // Symmetric margins let the HBox center every item on the same 80-unit row.
        left.GetNode<Control>("PortraitContainer").AddThemeConstantOverride("margin_bottom", 4);
        var potions = left.GetNode<Control>("PotionMarginifier/PotionContainer");
        potions.AddThemeConstantOverride("margin_bottom", 4);
        potions.GetNode<Control>("MarginContainer").AddThemeConstantOverride("margin_top", 6);
        left.OffsetBottom = 80;
        right.OffsetBottom = 80;
        if (left.GetNodeOrNull<HBoxContainer>("RoomIcons") is { } rooms)
        {
            rooms.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            rooms.Alignment = BoxContainer.AlignmentMode.Center;
            rooms.AddThemeConstantOverride("separation", Math.Min(gap, 18));
            var room = rooms.GetNode<Control>("RoomIconResizer");
            var floor = rooms.GetNode<Control>("FloorIcon/FloorIconPositioner");
            var boss = rooms.GetNode<Control>("BossIcon");
            foreach (var holder in new[] { room, floor, boss })
                holder.AddThemeConstantOverride("margin_top", 0);
            room.GetNode<Control>("RoomIcon").CustomMinimumSize = new(52, 52);
            room.GetNode<TextureRect>("RoomIcon/Icon").CustomMinimumSize = new(52, 52);
            floor.GetNode<TextureRect>("FloorInfoIcon").CustomMinimumSize = new(68, 64);
            boss.GetNode<TextureRect>("Icon").CustomMinimumSize = new(52, 52);
        }
        if (right.GetNodeOrNull<Control>("Padding") is { } padding) padding.Visible = false;
    }

    private void Settings(Control settings, LandscapeSafeBounds safe)
    {
        if (settings.GetNodeOrNull<Control>(Clipper) is not { } clip) return;
        clip.OffsetBottom = safe.Bottom - safe.CanvasHeight - 8;
        foreach (Node node in clip.GetChildren())
        {
            if (node is not Control panel || panel.GetNodeOrNull<VBoxContainer>("VBoxContainer") is not { } rows) continue;
            if (panel.Name == "GraphicsSettings")
            {
                foreach (string name in new[] { "Fullscreen", "FullscreenDivider", "DisplaySelection", "Line11", "AspectRatio", "Line10", "WindowResizing", "Line14", "VSync", "Line13" })
                    if (rows.GetNodeOrNull<Control>(name) is { } desktop) desktop.Hide();
                foreach (string name in new[] { "DisplayDropdown", "AspectRatioDropdown" })
                    if (panel.GetNodeOrNull<Control>(name) is { } popup) popup.Hide();
            }
            if (panel.GetType().Name == "NInputSettingsPanel")
            {
                InputColumns(panel, rows);
                continue;
            }
            panel.OffsetLeft = -530;
            panel.OffsetRight = 530;
            foreach (var name in new[] { "ShowMpDrawings", "ShowMpDrawingsDivider" })
                rows.GetNodeOrNull<Control>(name)?.Hide();
            // Hover-tip scripts inherit Control even on native MarginContainers.
            foreach (var row in rows.GetChildren().OfType<Control>())
            {
                if (!row.Visible || !row.IsClass("MarginContainer")) continue;
                row.CustomMinimumSize = new Vector2(row.CustomMinimumSize.X, 80);
                row.AddThemeConstantOverride("margin_left", 12);
                row.AddThemeConstantOverride("margin_right", 12);
                foreach (var field in row.GetChildren().OfType<Control>())
                {
                    if (field is RichTextLabel or Label) continue;
                    field.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
                }
            }
            if (panel.HasMethod("RefreshSize")) panel.CallDeferred("RefreshSize");
        }
        if (settings.GetNodeOrNull<Control>("ScrollContainer/Scrollbar") is { } scroll)
        {
            scroll.OffsetLeft = 566;
            scroll.OffsetRight = 614;
            scroll.AnchorTop = 0;
            scroll.AnchorBottom = 1;
            scroll.OffsetTop = clip.OffsetTop;
            scroll.OffsetBottom = clip.OffsetBottom;
        }
    }

    private static void InputColumns(Control panel, VBoxContainer rows)
    {
        panel.CustomMinimumSize = Vector2.Zero;
        panel.OffsetLeft = -518;
        panel.OffsetRight = 518;
        rows.CustomMinimumSize = Vector2.Zero;
        rows.GetNodeOrNull<Control>("Padding")?.Hide();
        rows.GetNodeOrNull<Control>("HBoxContainer/SteamInputPrompt")?.Hide();
        foreach (var row in rows.GetChildren().OfType<Control>())
        {
            if (row.Name == "KeyboardOnlyMode")
            {
                row.CustomMinimumSize = new(0, 80);
                row.AddThemeConstantOverride("margin_right", 0);
                continue;
            }
            if (row.CustomMinimumSize.X > 1036)
                row.CustomMinimumSize = new(0, row.CustomMinimumSize.Y);
            HBoxContainer? cells = row.Name == "Header" ? row as HBoxContainer :
                row.GetNodeOrNull<HBoxContainer>("MarginContainer/HBoxContainer");
            if (cells == null) continue;
            if (cells.GetParent() is MarginContainer margin)
                margin.AddThemeConstantOverride("margin_left", 0);
            // Keep the longest command within the shared 1036-unit grid.
            // 304 + 3 * (4 + 240) = 1036, including the binding minimums.
            cells.AddThemeConstantOverride("separation", 4);
            cells.Alignment = BoxContainer.AlignmentMode.Begin;
            foreach (var col in cells.GetChildren().OfType<Control>())
            {
                col.SizeFlagsHorizontal = col.GetIndex() == 0 ? Control.SizeFlags.Fill : Control.SizeFlags.ExpandFill;
                col.CustomMinimumSize = new(col.GetIndex() == 0 ? 304 : 240, col.CustomMinimumSize.Y);
                if (col.GetIndex() == 0 && col is Label command)
                    command.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            }
        }
        // Some settings rows start with a desktop minimum that clamps their
        // parent before the next container sort. Reapply the final right edge.
        panel.SetDeferred("offset_right", 518f);
        if (panel.HasMethod("RefreshSize")) panel.CallDeferred("RefreshSize");
    }

    private static void PlaceTip(Control tip, Control owner, LandscapeSafeBounds safe)
    {
        if (Text?.GetValue(tip) is not Control text || !text.IsVisibleInTree() || text.GetChildCount() == 0) return;
        Control? settings = null;
        Control? fieldRow = null;
        for (Node? c = owner; c != null; c = c.GetParent())
        {
            if (c is Control margin && c.IsClass("MarginContainer")) fieldRow ??= margin;
            if (c.GetType().Name == "NSettingsScreen") { settings = c as Control; break; }
        }
        if (settings == null)
        {
            // Preserve native multi-card previews and already safe placements.
            if (tip.GetNodeOrNull<Control>("cardHoverTipContainer") is { } cards && cards.GetChildCount() > 0) return;
            var rect = text.GetGlobalRect();
            var trigger = owner.GetGlobalRect();
            if (rect.Size.X <= 0 || rect.Size.Y <= 0 || trigger.Size.X <= 0 || trigger.Size.Y <= 0) return;
            var placed = PhoneMetrics.TextTip(safe, rect.Position.X, rect.Position.Y, rect.Size.X, rect.Size.Y,
                trigger.Position.X, trigger.Position.Y, trigger.End.X, trigger.End.Y);
            if (rect.Position.X != placed.x || rect.Position.Y != placed.y)
                text.GlobalPosition = new(placed.x, placed.y);
            return;
        }
        var column = text.GetGlobalRect();
        var row = owner.GetGlobalRect();
        float top = settings.GetNodeOrNull<Control>(Clipper)?.GetGlobalRect().Position.Y ?? safe.Top;
        var tick = owner.GetNodeOrNull<Control>("TickboxVisuals") ??
            fieldRow?.FindChild("TickboxVisuals", true, false) as Control;
        float? tickCenter = tick?.GetGlobalRect().GetCenter().X;
        var position = PhoneMetrics.SettingsTip(safe.CanvasWidth, top, safe.Bottom,
            row.GetCenter().Y, column.Size.X, column.Size.Y, tickCenter, safe.TouchTarget);
        // Only translate. The game owns the type size, colours and wrap width.
        text.GlobalPosition = new Vector2(position.x, position.y);
    }
}
