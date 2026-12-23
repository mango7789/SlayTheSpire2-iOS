using Godot;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Localization.Fonts;
using STS2Mobile.Platform;

namespace STS2Mobile.GameHost;

public sealed partial class PhoneLayout
{
    // Keep local slot labels out of the game's profile and Steam save formats.
    private const string NamesPath = "user://phone_profile_names.cfg";
    private readonly ConfigFile _names = new();
    private bool _loaded;
    private string Alias(int id)
    {
        if (!_loaded)
        {
            _loaded = true;
            if (Godot.FileAccess.FileExists(NamesPath)) _names.Load(NamesPath);
        }
        return _names.GetValue("names", id.ToString(), "").AsString();
    }

    // A local profile name may use a different script from the current UI.
    // Never add fallbacks to a shared theme resource.
    private static void NameFont(Control control, string name)
    {
        string key = control is RichTextLabel ? "normal_font" : "font";
        var font = control.GetThemeFont(key);
        foreach (char ch in name)
        {
            if (ch < 128 || font.HasChar(ch)) continue;
            string language = ch switch
            {
                >= '\u0e00' and <= '\u0e7f' => "tha",
                >= '\u0400' and <= '\u052f' => "rus",
                >= '\uac00' and <= '\ud7af' => "kor",
                >= '\u3040' and <= '\u30ff' => "jpn",
                _ => "zhs"
            };
            var fallback = FontManager.GetSubstituteFont(language, FontType.Regular);
            if (fallback == null || !fallback.HasChar(ch)) continue;
            if (!control.HasMeta("name_font") || control.GetMeta("name_font").AsGodotObject() != font)
            {
                font = new FontVariation { BaseFont = font };
                control.SetMeta("name_font", font);
                control.AddThemeFontOverride(key, font);
            }
            if (!font.Fallbacks.Contains(fallback))
                font.Fallbacks = new Godot.Collections.Array<Font>(font.Fallbacks) { fallback };
        }
    }

    private const int lineHeight = 42, iconHeight = 70, edge = 20, touchSize = 104;

    // The log has its own toggle under a slightly offset full-screen parent.
    private static void LayoutNotesButton(Control notes, LandscapeSafeBounds safe)
    {
        float headerY = safe.Top + 22 + lineHeight;
        float inset = (touchSize - iconHeight) / 2f;
        notes.Size = new(touchSize, touchSize);
        notes.GlobalPosition = new(safe.Right - edge - iconHeight - inset, headerY - touchSize / 2);
        notes.PivotOffset = notes.Size / 2;
        var scroll = notes.GetNode<Control>("Icon");
        scroll.OffsetTop = scroll.OffsetLeft = inset;
        scroll.OffsetBottom = scroll.OffsetRight = -inset;
        scroll.PivotOffset = scroll.Size / 2;
    }

    public Action<Control, VBoxContainer>? AddSyncButton { get; init; }

    private void Menu(Control root, LandscapeSafeBounds safe)
    {
        var menu = root.GetNode<VBoxContainer>("MainMenuTextButtons");
        Suppress(menu.GetNode<Control>("MultiplayerButton"));
        // SceneTree.Quit cannot close an iOS app. The in-run save action is separate.
        Suppress(menu.GetNode<Control>("QuitButton"));
        AddSyncButton?.Invoke(root, menu);
        if (!menu.HasMeta("phone_rows"))
        {
            menu.SetMeta("phone_rows", true);
            foreach (var item in menu.GetChildren().OfType<Control>()) item.VisibilityChanged += Invalidate;
        }
        menu.AddThemeConstantOverride("separation", 4);
        int rows = 0;
        foreach (var button in menu.GetChildren().OfType<Control>())
        {
            if (!button.Visible) continue;
            rows++;
            button.CustomMinimumSize = new(280, PhoneMetrics.MenuPitch - 4);
            FontSize(button.GetNodeOrNull<Label>("Label"), 38);
        }
        float shift = PhoneMetrics.MenuShift(safe, rows);
        Shift(root, "MainMenuTextButtons", 0, shift);
        Shift(root, "MainMenuBg/BgContainer/Control", 0, Math.Max(-100, shift));

        var backdrop = root.GetNode<Control>("MainMenuBg/BgContainer");
        // Only cover the canvas with the scenery. Keep the title at UI scale.
        float cover = Math.Max(1, Math.Max(safe.CanvasWidth / 2500f, safe.CanvasHeight / 1120f));
        foreach (string name in new[] { "Bg", "Fg" })
        {
            var art = backdrop.GetNode<Node2D>(name);
            art.Scale = Vector2.One * (0.51f * cover);
            art.Position = new Vector2(960, 516) * (1 - cover);
        }

        // Anchor both corners to the same two text rows. Keep the original
        // buttons as touch targets and center the visible icons inside them.
        const int headerFont = 28, gap = 16;
        float headerY = safe.Top + 22 + lineHeight;
        var open = root.GetNode<Control>("ChangeProfileButton");
        open.Size = new(408, touchSize);
        open.Position = new(safe.Left + edge - 8, headerY - touchSize / 2);
        open.PivotOffset = open.Size / 2;
        var row = open.GetNode<HBoxContainer>("HBoxContainer");
        row.Position = new(8, touchSize / 2 - lineHeight);
        var icon = row.GetNode<Control>("ProfileIcon");
        icon.CustomMinimumSize = new(62, iconHeight);
        icon.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        var margin = row.GetNode<MarginContainer>("MarginContainer");
        margin.AddThemeConstantOverride("margin_left", 0);
        row.AddThemeConstantOverride("separation", gap);
        var labels = margin.GetNode<VBoxContainer>("VBoxContainer");
        var description = labels.GetNode<Label>("Description");
        var title = labels.GetNode<Label>("Title");
        FontSize(description, headerFont);
        FontSize(title, headerFont);
        title.ClipText = true;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        title.CustomMinimumSize = new(316, lineHeight);
        description.CustomMinimumSize = new(0, lineHeight);
        if (SaveManager.Instance.IsProfileInitialized)
        {
            string alias = Alias(SaveManager.Instance.CurrentProfileId);
            if (!title.HasMeta("original_title") || title.Text != title.GetMeta("last_alias", "").AsString())
                title.SetMeta("original_title", title.Text);
            title.Text = alias.Length == 0 ? title.GetMeta("original_title").AsString() : alias;
            NameFont(title, alias);
            title.SetMeta("last_alias", alias);
        }
        var notes = root.GetNode<Control>("PatchNotesButton");
        LayoutNotesButton(notes, safe);
        var release = root.GetNode<Label>("ReleaseInfo");
        FontSize(release, headerFont);
        release.AddThemeFontOverride("font", description.GetThemeFont("font"));
        release.AddThemeConstantOverride("line_spacing", 0);
        release.Size = new(300, 2 * lineHeight);
        release.Position = new(notes.Position.X + (touchSize - iconHeight) / 2f - gap - release.Size.X, headerY - lineHeight);
        release.VerticalAlignment = VerticalAlignment.Center;
        release.SelfModulate = new Color(1, 0.94f, 0.78f, 0.94f);
        release.AddThemeConstantOverride("outline_size", 6);
        release.AddThemeColorOverride("font_outline_color", new Color(0.12f, 0.07f, 0.04f, 0.8f));
        // This sibling is above the submenu stack in the desktop scene.
        var stack = root.GetNode<Control>("Submenus");
        release.Visible = !stack.GetChildren().OfType<Control>().Any(c => c.Visible);
    }

    private void Profiles(Control root, LandscapeSafeBounds safe)
    {
        var cards = root.GetNode<HBoxContainer>("HBoxContainer");
        float top = (safe.Top + safe.Bottom - cards.Size.Y) / 2;
        cards.Position = new(cards.Position.X, top);
        var prompt = root.GetNode<Label>("ChooseProfileMessage");
        prompt.Position = new(prompt.Position.X, Math.Max(safe.Top, top - 112));
        for (int i = 1; i <= 3; i++)
        {
            int id = i;
            var card = cards.GetNode<Control>("ProfileButton" + id);
            var delete = root.GetNode<Control>("DeleteProfileButton" + id);
            delete.Position = new(delete.Position.X, top + cards.Size.Y - 40);
            var background = card.GetNode<Control>("Background");
            var label = background.GetNode<RichTextLabel>("Title");
            if (!label.HasMeta("original_title"))
            {
                label.SetMeta("original_title", label.Text);
                var edit = new Button {
                    Name = "EditName", Flat = true, FocusMode = Control.FocusModeEnum.None,
                    Position = new(98, 18), Size = new(314, 100), MouseFilter = Control.MouseFilterEnum.Stop
                };
                background.AddChild(edit);
                edit.AddChild(new TextureRect {
                    Texture = GD.Load<Texture2D>("res://images/atlases/ui_atlas.sprites/cursor_pencil.tres"),
                    Position = new(248, 16), Scale = Vector2.One * 0.7f, PivotOffset = new(32, 32),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                });
                edit.Pressed += () => EditName(root, label, id);
            }
            string alias = Alias(id);
            label.BbcodeEnabled = false;
            label.Text = alias.Length == 0 ? label.GetMeta("original_title").AsString() : alias;
            NameFont(label, alias);
            label.ClipContents = true;
        }
    }

    private HBoxContainer? _editor;
    private void PositionEditor(Window window)
    {
        if (_editor == null) return;
        float height = window.GetVisibleRect().Size.Y;
        float keyboard = DisplayServer.HasFeature(DisplayServer.Feature.VirtualKeyboard)
            ? DisplayServer.VirtualKeyboardGetHeight() * height / Math.Max(1, window.Size.Y) : 0;
        float y = Math.Max(8, (height - keyboard - _editor.Size.Y) / 2);
        if (Math.Abs(y - _editor.Position.Y) > 0.1f) _editor.Position = new(0, y);
    }

    private void EditName(Control root, RichTextLabel title, int id)
    {
        if (root.HasNode("NameEditor")) return;
        var shade = new ColorRect {
            Name = "NameEditor", Color = new Color(0, 0, 0, 0.68f), MouseFilter = Control.MouseFilterEnum.Stop
        };
        root.AddChild(shade);
        shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        shade.AddChild(row);
        row.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);
        _editor = row;
        row.TreeExiting += () => { if (_editor == row) _editor = null; };
        row.OffsetBottom = 104;
        row.AddThemeConstantOverride("separation", 24);
        var input = new LineEdit {
            CustomMinimumSize = new(600, 104), MaxLength = 12, Text = Alias(id),
            PlaceholderText = title.GetMeta("original_title").AsString(), Alignment = HorizontalAlignment.Center,
            VirtualKeyboardEnabled = true, ClearButtonEnabled = false
        };
        var font = title.GetThemeFont("normal_font");
        input.AddThemeFontOverride("font", font);
        NameFont(input, input.Text);
        input.TextChanged += text => NameFont(input, text);
        input.AddThemeFontSizeOverride("font_size", 38);
        var style = new StyleBoxFlat { BgColor = new Color("17252b"), BorderColor = new Color("63909a") };
        style.SetBorderWidthAll(3);
        style.SetCornerRadiusAll(10);
        input.AddThemeStyleboxOverride("normal", style);
        input.AddThemeStyleboxOverride("focus", style);
        row.AddChild(input);
        void Close()
        {
            if (shade.IsQueuedForDeletion()) return;
            input.ReleaseFocus();
            if (DisplayServer.HasFeature(DisplayServer.Feature.VirtualKeyboard)) DisplayServer.VirtualKeyboardHide();
            shade.QueueFree();
        }
        void Save()
        {
            if (shade.IsQueuedForDeletion()) return;
            string before = Alias(id);
            _names.SetValue("names", id.ToString(), input.Text.Trim());
            if (_names.Save(NamesPath) != Error.Ok)
            {
                _names.SetValue("names", id.ToString(), before);
                input.AddThemeColorOverride("font_color", Colors.Salmon);
                return;
            }
            Invalidate();
            Close();
        }
        void ActionButton(string caption, Action action, Color color)
        {
            var button = new Button { Text = caption, CustomMinimumSize = new(152, 104) };
            button.AddThemeStyleboxOverride("normal", style);
            button.AddThemeFontOverride("font", font);
            button.AddThemeFontSizeOverride("font_size", 34);
            button.AddThemeColorOverride("font_color", color);
            button.Pressed += action;
            row.AddChild(button);
        }
        ActionButton(Chinese ? "取消" : "Cancel", Close, Colors.White);
        ActionButton(Chinese ? "保存" : "Save", Save, Colors.Gold);
        input.TextSubmitted += _ => Save();
        input.GuiInput += e => {
            if (e is InputEventKey { Pressed: true, Keycode: Key.Escape }) { input.AcceptEvent(); Close(); }
        };
        shade.VisibilityChanged += () => { if (!shade.IsVisibleInTree()) Close(); };
        input.GrabFocus();
        input.Edit();
        input.SelectAll();
    }
}
