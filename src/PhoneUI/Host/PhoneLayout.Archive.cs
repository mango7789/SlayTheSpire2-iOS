using Godot;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen;
using MegaCrit.Sts2.Core.Localization;
using STS2Mobile.Platform;

namespace STS2Mobile.GameHost;

public sealed partial class PhoneLayout
{
    private static bool Chinese => LocManager.Instance?.Language?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true;

    private static void FontSize(Control? label, int points)
    {
        if (label is RichTextLabel)
            foreach (var key in LandscapeSafeArea.RichFontSizeNames)
                label.AddThemeFontSizeOverride(key, points);
        else if (label is Label) label.AddThemeFontSizeOverride("font_size", points);
    }

    private static void Scrollbar(Control view, float x, float top, float bottom)
    {
        if (view.GetNodeOrNull<Control>("Scrollbar") is not { } bar) return;
        bar.CustomMinimumSize = new(48, 0);
        bar.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        bar.Position = new(x, top);
        bar.Size = new(48, bottom - top);
    }

    private static void Statistics(Control root, LandscapeSafeBounds safe)
    {
        var view = root.GetNode<Control>("StatsGrid/ScrollableContent");
        var content = view.GetNode<MarginContainer>("Mask/Content");
        var (margin, width) = PhoneMetrics.StatsGrid(safe);
        var tabs = root.GetNode<Control>("Tabs");
        tabs.Position = new(tabs.Position.X, safe.Top + 16);
        view.OffsetTop = safe.Top + 112;
        view.OffsetBottom = safe.Bottom - safe.CanvasHeight;
        content.AddThemeConstantOverride("margin_top", 40);
        content.AddThemeConstantOverride("margin_bottom", 72);
        content.AddThemeConstantOverride("margin_left", margin);
        content.AddThemeConstantOverride("margin_right", (int)safe.CanvasWidth - width - margin);
        var rows = content.GetNode<Control>("StatsScrollableContainer");
        var details = rows.GetNode<MarginContainer>("OverallStats/OverallStatsDetails");
        details.AddThemeConstantOverride("margin_left", 0);
        var overall = details.GetNode<GridContainer>("GridContainer");
        var heroes = rows.GetNode<GridContainer>("CharacterStats/CharacterStatsContainer");
        foreach (var grid in new[] { overall, heroes })
        {
            grid.AddThemeConstantOverride("h_separation", 24);
            // NCharacterStats exposes a native MarginContainer as Godot.Node.
            foreach (var cell in grid.GetChildren())
            {
                if (!cell.IsClass("Control")) continue;
                cell.Set("size_flags_horizontal", (int)Control.SizeFlags.ExpandFill);
                if (grid == overall && cell is Control row) row.AddThemeConstantOverride("margin_left", 36);
                if (grid == heroes) cell.Set("custom_minimum_size", new Vector2((width - 24) / 2, 0));
            }
        }
        Scrollbar(view, margin + width + 36, 52, safe.Bottom - view.OffsetTop - 52);
    }

    private static void Collection(Control root, LandscapeSafeBounds safe)
    {
        var view = root.GetNode<Control>("ScreenContents");
        var content = view.GetNode<MarginContainer>("Content");
        content.CustomMinimumSize = Vector2.Zero;
        content.AddThemeConstantOverride("margin_top", 80);
        content.AddThemeConstantOverride("margin_bottom", (int)(safe.CanvasHeight - safe.Bottom) + 80);
        var list = content.GetNodeOrNull<VBoxContainer>("Relics") ?? content.GetNode<VBoxContainer>("PotionsContainer");
        list.AddThemeConstantOverride("separation", 18);
        foreach (var category in list.GetChildren().OfType<Control>())
        {
            category.GetNodeOrNull<Control>("Spacer")?.Hide();
            FontSize(category.GetNodeOrNull<Control>("Header") ?? category.GetNodeOrNull<Control>("HBoxContainer/Header"), 26);
        }
        // The old desktop minimum may still be cached after hiding spacers.
        // Recompute height once the nested containers finish their layout pass.
        content.AnchorBottom = 0;
        void FitContent()
        {
            if (!GodotObject.IsInstanceValid(content) || !content.IsInsideTree()) return;
            var height = Math.Max(view.Size.Y, content.GetCombinedMinimumSize().Y);
            content.Size = new(content.Size.X, height);
        }
        if (!content.HasMeta("phone_content"))
        {
            content.SetMeta("phone_content", true);
            content.MinimumSizeChanged += FitContent;
        }
        FitContent();
        Scrollbar(view, Math.Min(safe.Right - 72, safe.CanvasWidth / 2 + 596), safe.Top + 80, safe.Bottom - 80);
    }

    private void Deck(Control root, LandscapeSafeBounds safe)
    {
        if (root.GetNodeOrNull<MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid>("CardGrid") is not { } grid ||
            grid.GetNodeOrNull<Control>("ScrollContainer") is not { } scroll) return;
        // Keep clipping at the screen edge. A shortened grid also draws the
        // native black border across the last visible row of cards.
        grid.ClipContents = true;
        grid.OffsetBottom = 0;
        grid.OffsetTop = 162;
        grid.GetNodeOrNull<Control>("BorderGradient")?.Hide();
        scroll.OffsetLeft = safe.Left + 208;
        scroll.OffsetRight = safe.Right - safe.CanvasWidth - 4;
        if (scroll.GetNodeOrNull<Control>("SortingOptions") is { } sort)
        {
            sort.OffsetLeft = 0;
            sort.OffsetRight = 0;
            sort.OffsetTop = 10;
            sort.OffsetBottom = 70;
            grid.YOffset = 18;
        }
        if (root.GetNodeOrNull<Control>("ViewUpgrades") is { } show)
            show.Position = new(safe.Left, safe.Bottom - 200);
        if (root.GetNodeOrNull<Control>("BottomText") is { } caption)
        {
            _caption = caption;
            // Float the original caption over the grid without intercepting card taps.
            float width = Math.Min(534, scroll.GetGlobalRect().Size.X);
            if (caption.GetNodeOrNull<RichTextLabel>("MarginContainer/BottomLabel") is { } label)
            {
                label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                label.CustomMinimumSize = new(width - 32, 0);
                label.HorizontalAlignment = HorizontalAlignment.Center;
            }
            caption.MouseFilter = Control.MouseFilterEnum.Ignore;
            foreach (var child in caption.FindChildren("*", "Control", true, false).OfType<Control>())
                child.MouseFilter = Control.MouseFilterEnum.Ignore;
            caption.Size = new(width, 0);
            caption.GlobalPosition = new(scroll.GetGlobalRect().GetCenter().X - caption.Size.X / 2,
                safe.Bottom - 12 - caption.Size.Y);
        }
    }

    private static void Library(Control root, LandscapeSafeBounds safe)
    {
        var side = root.GetNode<Control>("Sidebar");
        var fields = side.GetNode<MarginContainer>("MarginContainer");
        var top = fields.GetNode<VBoxContainer>("TopVBox");
        var bottom = fields.GetNode<VBoxContainer>("BottomVBox");
        var edge = MathF.Ceiling(safe.Left);
        side.OffsetRight = edge + 416;
        fields.AddThemeConstantOverride("margin_left", (int)edge + 16);
        Suppress(bottom.GetNode<Control>("MultiplayerCards"));
        // Keep the original tickboxes, focus connections and filters. Only change
        // the arrangement of the four rarity options to free a row for Back.
        var rarity = top.GetNode<VBoxContainer>("RarityModule/RarityToggler");
        if (!rarity.HasNode("Options"))
        {
            var choices = rarity.GetChildren().OfType<Control>().ToArray();
            var grid = new GridContainer { Name = "Options", Columns = 2 };
            rarity.AddChild(grid);
            foreach (var choice in choices)
            {
                choice.Reparent(grid, false);
                choice.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            }
        }
        var pools = top.GetNode<GridContainer>("PoolFilters");
        pools.Columns = 5;
        foreach (var filter in pools.GetChildren().OfType<Control>())
        {
            filter.CustomMinimumSize = new(76, 76);
            if (filter.GetNodeOrNull<Control>("Image") is { } icon)
            {
                icon.OffsetLeft = icon.OffsetTop = -34;
                icon.OffsetRight = icon.OffsetBottom = 34;
            }
        }
        var search = top.GetNode<Control>("SearchBar");
        search.CustomMinimumSize = new(0, 60);
        search.GetNode<LineEdit>("TextArea").AddThemeFontSizeOverride("font_size", 28);
        foreach (var sort in new[] {"CardTypeModule/CardTypeSorter", "RarityModule/RaritySorter", "CostModule/CostSorter", "AlphabetSorter"})
        {
            var button = top.GetNode<Control>(sort);
            button.CustomMinimumSize = new(0, 52);
            FontSize(button.GetNodeOrNull<Control>("HBoxContainer/Label"), 28);
        }
        foreach (var group in new[] {"CardTypeModule/CardTypeToggler", "CostModule/CostToggler"})
        {
            var toggles = top.GetNode<HBoxContainer>(group);
            toggles.Alignment = BoxContainer.AlignmentMode.Center;
            toggles.AddThemeConstantOverride("separation", 6);
            foreach (var choice in toggles.GetChildren().OfType<Control>())
            {
                if (choice.Name == "Indent") { choice.Hide(); continue; }
                choice.CustomMinimumSize = new(68, 64);
                if (group.StartsWith("Cost") && choice.GetNodeOrNull<Control>("Image") is { } icon)
                {
                    icon.PivotOffset = icon.Size / 2;
                    icon.Scale = Vector2.One * 1.23f;
                }
            }
        }
        if (!bottom.HasNode("Options"))
        {
            var pair = new HBoxContainer { Name = "Options" };
            bottom.AddChild(pair);
            foreach (var key in new[] {"Stats", "Upgrades"})
            {
                var toggle = bottom.GetNode<Control>(key);
                toggle.Reparent(pair, false);
                toggle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            }
        }
        foreach (var box in new[] { rarity.GetNode<Control>("Options"), bottom.GetNode<Control>("Options") })
            foreach (var toggle in box.GetChildren().OfType<Control>())
            {
                toggle.CustomMinimumSize = new(0, 50);
                FontSize(toggle.GetNodeOrNull<Control>("Label"), 27);
                if (toggle.GetNodeOrNull<Control>("TickboxVisuals") is { } tick)
                    tick.Scale = Vector2.One * (tick.Size.X > 50 ? 0.78f : 0.96f);
            }
        int lines = (pools.GetChildren().OfType<Control>().Count(c => c.Visible) + 4) / 5;
        int gap = (int)Math.Clamp((safe.Bottom - 816 - 76 * (lines - 1)) / 5, 2, 20);
        if (lines > 1 && safe.Bottom < 888)
        {
            // At maximum zoom the unlocked pools need a second row.
            foreach (var filter in pools.GetChildren().OfType<Control>())
                filter.CustomMinimumSize = new(76, 64);
            foreach (var group in new[] {"CardTypeModule/CardTypeToggler", "CostModule/CostToggler"})
                foreach (var choice in top.GetNode<Control>(group).GetChildren().OfType<Control>())
                    if (choice.Visible) choice.CustomMinimumSize = new(68, 54);
        }
        foreach (var path in new[] { "Spacer", "Spacer2", "RarityModule/Spacer", "CardTypeModule/Spacer", "CostModule/Spacer" })
            if (top.GetNodeOrNull<Control>(path) is { } spacer) spacer.CustomMinimumSize = new(0, gap);
        bottom.SizeFlagsVertical = Control.SizeFlags.ShrinkEnd;
        fields.AddThemeConstantOverride("margin_bottom", Math.Max((int)(safe.CanvasHeight - safe.Bottom) + 138,
            (int)safe.CanvasHeight - 824));
        var cards = root.GetNode<Control>("CardGrid");
        cards.OffsetLeft = edge + 416;
        cards.OffsetRight = safe.Right - safe.CanvasWidth;
        var count = root.GetNode<Control>("CardCountLabel");
        count.Position = new(safe.Right - count.Size.X - 12, safe.Bottom - count.Size.Y - 8);
    }

    private static void Bestiary(Control root, LandscapeSafeBounds safe)
    {
        Suppress(root.GetNode<Control>("UnderConstruction"));
        var sidebar = root.GetNode<Control>("Sidebar");
        float inset = MathF.Max(0, (safe.Width - 1560) / 2);
        float left = safe.Left + inset + 100;
        sidebar.Position = new(safe.Right - inset - 400, 0);
        Scrollbar(sidebar, 316, safe.Top + 76, safe.Bottom - 76);
        foreach (var name in new[] { "MoveContainer", "StatsContainer" })
        {
            var group = root.GetNode<Control>(name);
            // Both native mode tweens finish at x=242. Inset their contents
            // instead of racing a tween that owns the outer panel position.
            group.AddThemeConstantOverride("margin_left", (int)(left - 242 + 24));
        }
        if (root.GetNodeOrNull<Label>("StatsContainer/VBoxContainer/StatsHeader") is { } header)
            header.Text = Chinese ? "统计" : "Stats";
        var mode = root.GetNode<Control>("ModeButton");
        mode.Position = new(Math.Max(left, safe.Left + 226), safe.Bottom - 104);
        // Size just the preview model, leaving the battle actors and VFX alone.
        var layout = root.GetNode<Control>("LayoutContainer");
        foreach (var child in layout.GetChildren().OfType<Control>())
        {
            if (child.GetNodeOrNull<Control>("MonsterVisuals/MonsterVisualsContainer") is not { } pivot) continue;
            var hit = pivot.GetNodeOrNull<Control>("Creature/Hitbox");
            if (hit == null || hit.Size.X < 1 || hit.Size.Y < 1) continue;
            float factor = Math.Clamp(Math.Min(528 / hit.Size.X, 400 / hit.Size.Y), 1, 2.2f);
            pivot.Scale = Vector2.One * factor;
        }
    }

    private static void History(Control root, LandscapeSafeBounds safe)
    {
        var view = root.GetNode<Control>("ScreenContents");
        var content = view.GetNode<MarginContainer>("Content");
        var body = content.GetNode<VBoxContainer>("Container");
        var width = Math.Max(1220, Math.Min(1420, safe.Width - 384));
        body.CustomMinimumSize = new(width, 0);
        var build = body.GetNode<RichTextLabel>("TopSection/RightAlignedStuff/BuildLabel");
        build.Visible = !build.Text.Contains("NON-RELEASE-VERSION");
        if (typeof(NRunHistory).GetField("_history", Fields)?.GetValue(root) is RunHistory history &&
            typeof(NRunHistory).GetField("_dateTimeLocString", Fields)?.GetValue(root) is LocString date)
        {
            var local = DateTimeOffset.FromUnixTimeSeconds(history.StartTime).ToLocalTime();
            date.Add("Time", local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
            body.GetNode<RichTextLabel>("TopSection/RightAlignedStuff/DateLabel").Text = date.GetFormattedText();
        }
        body.GetNode<Control>("Spacer").Hide();
        if (body.GetNodeOrNull<RichTextLabel>("MarginContainer/HBoxContainer/DeathQuoteLabel") is { } quote)
        {
            quote.Set("MaxFontSize", 28);
            FontSize(quote, 28);
        }
        content.AddThemeConstantOverride("margin_bottom", (int)(safe.CanvasHeight - safe.Bottom) + 60);
        var map = body.GetNode<MarginContainer>("CenterContainer/MapPointHistoryContainer");
        var acts = map.GetNode<VBoxContainer>("MapPointHistory/Acts");
        map.AddThemeConstantOverride("margin_left", 0);
        map.AddThemeConstantOverride("margin_right", 0);
        // The engine puts one act on each row, with one interactive icon per floor.
        int rows = 0;
        foreach (var act in acts.GetChildren().OfType<HBoxContainer>())
        {
            if (act.IsQueuedForDeletion()) continue;
            rows++;
            if (act.GetNodeOrNull<Label>("Title") is { } title)
            {
                FontSize(title, 32);
                title.HorizontalAlignment = HorizontalAlignment.Left;
            }
            int count = Math.Max(1, act.GetChildCount() - 1);
            int side = Math.Clamp((int)(width - 156) / count - 4, 48, 84);
            foreach (var entry in act.GetChildren().OfType<Control>().Where(c => c is not Label))
            {
                entry.CustomMinimumSize = new(side, 80);
                if (entry.GetNodeOrNull<Control>("Icon") is { } icon)
                {
                    icon.PivotOffset = icon.Size / 2;
                    icon.Scale = Vector2.One * 0.9f;
                }
            }
        }
        map.CustomMinimumSize = new(width, Math.Max(100, rows * 88));
        foreach (string section in new[] { "RelicHistory", "DeckHistory" })
        {
            var block = body.GetNode<Control>(section);
            if (block.GetNodeOrNull<RichTextLabel>("Header") is { } heading)
            {
                heading.Set("MaxFontSize", 30);
                heading.CustomMinimumSize = new(0, 46);
                FontSize(heading, 30);
            }
            block.GetNode<MarginContainer>("MarginContainer").AddThemeConstantOverride("margin_left", 8);
        }
        var deck = body.GetNode<HFlowContainer>("DeckHistory/MarginContainer/CardContainer");
        deck.AddThemeConstantOverride("v_separation", 8);
        foreach (var entry in deck.GetChildren().OfType<Control>())
        {
            entry.CustomMinimumSize = new(272, 54);
            if (entry.GetNodeOrNull<Control>("Card") is { } card) card.Scale = Vector2.One * 1.35f;
            if (entry.GetNodeOrNull<MarginContainer>("MarginContainer") is not { } text) continue;
            text.OffsetLeft = 54;
            text.AnchorRight = 1;
            text.OffsetRight = -4;
            if (text.GetNodeOrNull<Label>("Label") is { } name)
            {
                name.Set("MaxFontSize", 28);
                FontSize(name, 28);
            }
        }
        var relics = body.GetNode<HFlowContainer>("RelicHistory/MarginContainer/RelicsContainer");
        foreach (var entry in relics.GetChildren().OfType<Control>())
        {
            entry.CustomMinimumSize = new(88, 88);
            if (entry.GetNodeOrNull<Control>("Relic") is { } relic) relic.Scale = Vector2.One * 1.25f;
        }
        Scrollbar(view, safe.Right - 68, 80, safe.Bottom - 80);
    }
}
