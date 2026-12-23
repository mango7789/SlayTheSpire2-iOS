using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Localization;
using Result = SyncManager.Result;

namespace STS2MobileIos.Patches;

internal static class ManualSyncMenu
{
    static string L(string zh, string en) => LocManager.Instance?.Language?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true ? zh : en;
    static string Title => L("存档同步", "Save Sync");
    static bool CanRead(string path, string json)
    {
        try
        {
            return path.EndsWith("/progress.save", StringComparison.Ordinal)
                ? SaveManager.FromJson<SerializableProgress>(json).Success
                : SaveManager.FromJson<SerializableRun>(json).Success;
        }
        catch { return false; }
    }

    static async Task<Result> ApplyDownload(Control screen)
    {
        try
        {
            var saves = SaveManager.Instance;
            if (saves.CurrentRunSaveTask is { IsCompleted: false } writing) await writing;
            var game = NGame.Instance;
            if (!GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree() ||
                game?.MainMenu != screen || game.CurrentRunNode != null || !saves.IsProfileInitialized ||
                saves.CurrentRunSaveTask is { IsCompleted: false }) return Result.Ready;

            return SyncManager.ApplyAtMenu(saves.CurrentProfileId, CanRead, () =>
            {
                // Match the game's profile switch without changing profile or preferences.
                var progress = saves.InitProgressData();
                if (!progress.Success) throw new InvalidOperationException("Could not load synchronized profile");
                game.ReloadMainMenu();
            });
        }
        catch { return Result.Error; }
    }

    static Label Text(string value, int size = 28)
    {
        var label = new Label { Text = value, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", new Color("fff3d9"));
        return label;
    }

    static Button ActionButton(string text, int width = 320)
    {
        var button = new Button { Text = text, CustomMinimumSize = new(width, 64),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        button.AddThemeFontSizeOverride("font_size", 28);
        button.AddThemeColorOverride("font_color", new Color("ffda56"));
        foreach (var (state, color) in new[] { ("normal","2c444f"), ("hover","395c6d"), ("pressed","20323b"), ("disabled","202d34") })
            button.AddThemeStyleboxOverride(state, new StyleBoxFlat { BgColor = new Color(color) });
        return button;
    }

    internal static void Attach(Control screen, VBoxContainer menu)
    {
        var settings = menu.GetNode<NClickableControl>("SettingsButton");
        var button = menu.GetNodeOrNull<NClickableControl>("SaveSync");
        if (button == null)
        {
            // Use the game's menu animation and touch target without copying the settings signal.
            button = (NClickableControl)settings.Duplicate(14);
            button.Name = "SaveSync";
            menu.AddChild(button);
            menu.MoveChild(button, settings.GetIndex());
            button.Released += _ => Show(screen, settings.GetNode<Label>("Label").GetThemeFont("font"));
        }
        var label = button.GetNode<Label>("Label");
        var font = settings.GetNode<Label>("Label").GetThemeFont("font");
        if (label.GetThemeFont("font") != font) label.AddThemeFontOverride("font", font);
        label.Text = Title;
        label.PivotOffset = label.Size / 2;
    }

    static string Message(Result? state) => state switch
    {
        Result.Ready => L("等待载入存档", "Waiting to load saves"),
        Result.Applied => L("同步完成", "Synced"),
        Result.Unpaired => L("请先在 Mac 上用 Steam Guard 配对", "Pair on your Mac with Steam Guard first"),
        Result.Auth => L("授权已失效，请重新配对", "Pair again with Steam Guard"),
        Result.Uploaded => L("已上传并校验", "Upload verified"),
        Result.Identical => L("无需更新", "No changes"),
        Result.Empty => L("没有可同步的存档", "No saves found"),
        Result.ReadOnly => L("当前配对仅允许下载", "Download-only pairing"),
        Result.Busy => L("正在同步", "Sync in progress"),
        Result.Conflict => L("存档有冲突，已停止同步", "Conflicting saves. Sync stopped"),
        Result.Changed => L("存档已变化，请重新检查", "Saves changed. Check again"),
        Result.Error => L("同步未完成，请检查存档后重试", "Sync incomplete. Check your saves and retry"),
        _ => L("同步进度、当前对局和历史记录", "Progress, current runs and run history")
    };

    static StyleBoxTexture Art(string name, int edge)
    {
        var box = new StyleBoxTexture
        {
            Texture = GD.Load<Texture2D>("res://images/atlases/ui_atlas.sprites/" + name + ".tres"),
            TextureMarginLeft = edge, TextureMarginRight = edge,
            TextureMarginBottom = edge, TextureMarginTop = edge
        };
        foreach (var side in new[] { Side.Left, Side.Top, Side.Right, Side.Bottom }) box.SetContentMargin(side, 0);
        return box;
    }

    static Button Choice(string text, bool cancel = false)
    {
        var b = ActionButton(text, 288);
        var skin = Art(cancel ? "popup_cancel_button" : "popup_confirm_button", 26);
        foreach (var (state, brightness) in new[] { ("normal",1f), ("hover",1.22f), ("pressed",.82f), ("disabled",.78f) })
        {
            var variant = (StyleBoxTexture)skin.Duplicate();
            variant.ModulateColor = new Color(brightness, brightness, brightness);
            b.AddThemeStyleboxOverride(state, variant);
        }
        b.AddThemeConstantOverride("outline_size", 5);
        b.AddThemeColorOverride("font_outline_color", new Color("18222a"));
        b.AddThemeColorOverride("font_color", new Color("ffefcc"));
        b.AddThemeColorOverride("font_disabled_color", new Color("c8d4d7"));
        return b;
    }

    sealed class SlotCard
    {
        readonly Label _date, _summary, _title;
        readonly StyleBoxFlat _skin;
        public PanelContainer Panel { get; }
        int _number;
        public void Highlight(bool on) => _skin.BorderColor = new Color(on ? "ffce63" : "637378");
        void Number(int number)
        {
            if (_number == number) return;
            _number = number;
            _title.Text = L($"{number} 号存档", $"Profile {number}");
            _icon.Texture = GD.Load<Texture2D>($"res://images/ui/profile/profile_icon_{number}.png");
        }
        readonly TextureRect _icon;
        internal SlotCard(GridContainer grid, int number)
        {
            var panel = Panel = new PanelContainer { CustomMinimumSize = new(566, 116), MouseFilter = Control.MouseFilterEnum.Stop };
            var skin = _skin = new StyleBoxFlat { BgColor = new Color("132127dd"), BorderColor = new Color("637378"),
                ContentMarginLeft = 18, ContentMarginRight = 18, ContentMarginTop = 8, ContentMarginBottom = 8 };
            skin.SetBorderWidthAll(2);
            skin.SetCornerRadiusAll(9);
            panel.AddThemeStyleboxOverride("panel", skin);
            grid.AddChild(panel);
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 16);
            panel.AddChild(line);
            _icon = new TextureRect {
                CustomMinimumSize = new(60, 74), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
            };
            line.AddChild(_icon);
            var column = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            line.AddChild(column);
            var header = new HBoxContainer();
            column.AddChild(header);
            var title = _title = Text("", 29);
            Number(number);
            title.AddThemeColorOverride("font_color", new Color("ffd362"));
            header.AddChild(title);
            _date = Text("", 24);
            _date.HorizontalAlignment = HorizontalAlignment.Right;
            _date.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            _date.AddThemeColorOverride("font_color", new Color("9addee"));
            header.AddChild(_date);
            _summary = Text("", 25);
            _summary.HorizontalAlignment = HorizontalAlignment.Left;
            column.AddChild(_summary);
            foreach (var child in panel.FindChildren("*", "Control", true, false).OfType<Control>())
                child.MouseFilter = Control.MouseFilterEnum.Ignore;
        }

        internal void Set(SyncManager.Slot slot, string placeholder)
        {
            if (slot != null) Number(slot.Number);
            bool exists = slot?.Exists == true;
            _icon.Modulate = new Color(1, 1, 1, exists ? 1 : .5f);
            _date.Text = slot?.Updated?.ToString("yyyy-MM-dd  HH:mm") ?? "";
            _summary.Modulate = new Color(1, 1, 1, exists ? 1 : .65f);
            if (!exists)
            {
                _summary.Text = slot == null ? placeholder : L("空存档", "Empty");
                return;
            }
            string played = slot.Seconds is long sec ? $"{sec / 3600:D2}:{sec / 60 % 60:D2}:{sec % 60:D2}" : "--";
            string run = slot.Floor is long floor ? L($"第 {floor} 层", $"Floor {floor}") : L("无对局", "No run");
            _summary.Text = L($"时长 {played}    {run}    历史 {slot.History}", $"{played}    {run}    History {slot.History}");
        }
    }

    sealed class SlotGrid
    {
        readonly SlotCard[] _phone = new SlotCard[3], _cloud = new SlotCard[3];
        readonly Label[] _action = new Label[3];
        readonly TextureRect[] _ticks = new TextureRect[3];
        readonly int[] _left = { 1, 2, 3 };
        SyncManager.Pairing _route = new(new[] { 1, 2, 3 }, 0);
        SyncManager.Comparison _source;
        readonly Control _shade;
        readonly Texture2D _on = GD.Load<Texture2D>("res://images/atlases/ui_atlas.sprites/checkbox_ticked.tres");
        readonly Texture2D _off = GD.Load<Texture2D>("res://images/atlases/ui_atlas.sprites/checkbox_unticked.tres");
        public event Action<SyncManager.Comparison> Changed;
        public bool Enabled;
        public bool Dragging => _start != null || _settling;

        internal SlotGrid(GridContainer grid, Control shade)
        {
            _shade = shade;
            grid.AddChild(new Control());
            grid.AddChild(Text(L("本机", "On this iPhone"), 30));
            grid.AddChild(new Control());
            grid.AddChild(Text(L("Steam 云端", "Steam Cloud"), 30));
            for (int i = 0; i < 3; i++)
            {
                int row = i;
                var tick = new TextureRect { CustomMinimumSize = new(56, 48), MouseFilter = Control.MouseFilterEnum.Stop,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered };
                grid.AddChild(tick);
                _ticks[i] = tick;
                _phone[i] = new SlotCard(grid, i + 1);
                _action[i] = Text("", 28);
                _action[i].CustomMinimumSize = new(150, 0);
                _action[i].AddThemeConstantOverride("outline_size", 6);
                _action[i].AddThemeColorOverride("font_outline_color", new Color("21160f"));
                grid.AddChild(_action[i]);
                _cloud[i] = new SlotCard(grid, i + 1);
                tick.GuiInput += e => Gesture(tick, row, false, e);
                _phone[i].Panel.GuiInput += e => Gesture(_phone[row].Panel, row, false, e);
                _cloud[i].Panel.GuiInput += e => Gesture(_cloud[row].Panel, row, true, e);
            }
        }

        internal void Phone(SyncManager.Slot[] slots, string message = "")
        {
            for (int i = 0; i < 3; i++) _phone[i].Set(slots?[_left[i]-1], message);
        }
        internal void Cloud(SyncManager.Slot[] slots, string message = "")
        {
            for (int i = 0; i < 3; i++)
            {
                _cloud[i].Set(slots?[_route.CloudSlot(_left[i])-1], message);
                _action[i].Text = "";
                _ticks[i].Texture = null;
            }
        }

        internal void Show(SyncManager.Comparison comparison)
        {
            _source = comparison;
            _route = _route.WithSelection(0);
            Enabled = true;
            Refresh();
        }

        void Refresh()
        {
            var all = _source.Select(_route.WithSelection(7));
            Phone(all.PhoneSlots);
            Cloud(all.CloudSlots);
            for (int i = 0; i < 3; i++)
            {
                int number = _left[i];
                var state = all.Suggested.ForSlot(number);
                var (text, color) = state switch
                {
                    SyncManager.Plan.State.Upload => (L("上传 →", "Upload"), "ffcd54"),
                    SyncManager.Plan.State.Download => (L("← 下载", "Download"), "77dfff"),
                    SyncManager.Plan.State.Both => (L("双向同步", "Sync both"), "ffde93"),
                    SyncManager.Plan.State.Conflict => (L("有冲突", "Conflict"), "ff9688"),
                    SyncManager.Plan.State.LocalOnly => (L("仅本机", "Local only"), "ffe3b8"),
                    _ => (all.PhoneSlots[number-1].Exists ? L("一致", "Same") : "", "cadbc4")
                };
                _action[i].Text = text;
                _action[i].AddThemeColorOverride("font_color", new Color(color));
                bool selectable = state is SyncManager.Plan.State.Upload or SyncManager.Plan.State.Download or SyncManager.Plan.State.Both;
                _ticks[i].Texture = selectable ? (_route.Includes(number) ? _on : _off) : null;
                _phone[i].Highlight(_route.Includes(number));
                _cloud[i].Highlight(_route.Includes(number));
            }
            Changed?.Invoke(_source.Select(_route));
        }

        Control _start, _ghost;
        Tween _lift;
        bool _settling;
        int _target = -1;

        Control FloatingCopy(Control original, bool raised)
        {
            var copy = (PanelContainer)original.Duplicate(0);
            copy.MouseFilter = Control.MouseFilterEnum.Ignore;
            var skin = (StyleBoxFlat)original.GetThemeStylebox("panel").Duplicate();
            if (raised)
            {
                skin.ShadowSize = 13;
                skin.ShadowOffset = new Vector2(0, 7);
                skin.ShadowColor = new Color(0, 0, 0, .52f);
                skin.BorderColor = new Color("ffdb83");
                skin.BgColor = new Color("192e36");
                copy.ZIndex = 1;
            }
            copy.AddThemeStyleboxOverride("panel", skin);
            _shade.AddChild(copy);
            copy.Size = original.Size;
            copy.PivotOffset = original.Size / 2;
            copy.GlobalPosition = original.GlobalPosition;
            return copy;
        }

        int HitRow(Vector2 point)
        {
            for (int i = 0; i < 3; i++)
                if (_phone[i].Panel.GetGlobalRect().HasPoint(point) ||
                    _cloud[i].Panel.GetGlobalRect().HasPoint(point)) return i;
            return -1;
        }

        void Aim(int row)
        {
            if (row == _target) return;
            if (_target >= 0)
            {
                bool selected = _route.Includes(_left[_target]);
                _phone[_target].Highlight(selected);
                _cloud[_target].Highlight(selected);
                _phone[_target].Panel.Modulate = _cloud[_target].Panel.Modulate = Colors.White;
            }
            _target = row;
            if (row < 0) return;
            _phone[row].Highlight(true);
            _cloud[row].Highlight(true);
            _phone[row].Panel.Modulate = _cloud[row].Panel.Modulate = new Color(1.22f, 1.22f, 1.22f);
        }

        void Drop(int row, bool right, int target)
        {
            Aim(-1);
            _lift?.Kill();
            var column = right ? _cloud : _phone;
            var source = column[row].Panel;
            bool swap = target >= 0 && target != row;
            var destination = swap ? column[target].Panel : source;
            var moving = _ghost ?? FloatingCopy(source, true);
            _ghost = null;
            var other = swap ? FloatingCopy(destination, false) : null;
            source.Modulate = destination.Modulate = Colors.Transparent;
            _settling = true;
            if (swap)
            {
                _route = _route.Swap(_left[row], _left[target]);
                // Only reorder the dragged column. The opposite card stays under the drop target.
                if (!right) (_left[row], _left[target]) = (_left[target], _left[row]);
                Refresh();
            }
            double duration = swap ? .22 : .16;
            var slide = _shade.CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            slide.TweenProperty(moving, "global_position", destination.GlobalPosition, duration);
            slide.TweenProperty(moving, "scale", Vector2.One, duration);
            if (other != null) slide.TweenProperty(other, "global_position", source.GlobalPosition, duration);
            slide.Finished += () =>
            {
                moving.QueueFree();
                other?.QueueFree();
                source.Modulate = destination.Modulate = Colors.White;
                _settling = false;
            };
        }

        Vector2 _origin;
        int _pointer;
        ulong _lastTouch;
        void Gesture(Control card, int row, bool right, InputEvent e)
        {
            if (!Enabled || _settling || _source == null) return;
            Vector2 position;
            bool press = false, release = false, cancel = false;
            int pointer = -1;
            switch (e)
            {
                case InputEventScreenTouch touch:
                    pointer = touch.Index;
                    position = touch.Position;
                    press = touch.Pressed;
                    cancel = touch.Canceled;
                    release = !press || cancel;
                    break;
                case InputEventScreenDrag drag:
                    pointer = drag.Index;
                    position = drag.Position;
                    break;
                case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                    position = button.Position;
                    press = button.Pressed;
                    release = !press;
                    break;
                case InputEventMouseMotion motion:
                    position = motion.Position;
                    break;
                default: return;
            }
            if (pointer >= 0) _lastTouch = Time.GetTicksMsec();
            else if (Time.GetTicksMsec() - _lastTouch < 450) return;
            var point = card.GetGlobalTransform() * position;
            if (press && !cancel && _start == null)
            {
                _start = card;
                _pointer = pointer;
                _origin = point;
            }
            if (_start != card || pointer != _pointer) return;
            card.AcceptEvent();
            var delta = point - _origin;
            bool isCard = card != _ticks[row];
            if (_ghost == null && isCard && !release && delta.LengthSquared() > 16 * 16)
            {
                _ghost = FloatingCopy(card, true);
                card.Modulate = new Color(1, 1, 1, .28f);
                _lift = _ghost.CreateTween().SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
                _lift.TweenProperty(_ghost, "scale", Vector2.One * 1.045f, .11);
            }
            if (_ghost != null)
            {
                _ghost.GlobalPosition = card.GlobalPosition + delta - new Vector2(0, 10);
                int over = HitRow(point);
                Aim(over == row ? -1 : over);
            }
            if (!release) return;
            _start = null;
            if (_ghost != null || delta.LengthSquared() > 16 * 16)
            {
                if (isCard) Drop(row, right, cancel ? -1 : HitRow(point));
                return;
            }
            if (cancel || _ticks[row].Texture == null) return;
            _route = _route.Toggle(_left[row]);
            Refresh();
        }

        internal void Finish(SyncManager.Plan plan)
        {
            for (int i = 0; i < 3; i++)
            {
                _ticks[i].Texture = null;
                _action[i].Text = "";
                if (!_route.Includes(_left[i])) continue;
                _phone[i].Highlight(false);
                _cloud[i].Highlight(false);
                var direction = plan.ForSlot(_left[i]);
                if (direction is SyncManager.Plan.State.Download or SyncManager.Plan.State.Both)
                    _phone[i].Set(null, L("已下载", "Downloaded"));
                if (direction is SyncManager.Plan.State.Upload or SyncManager.Plan.State.Both)
                    _cloud[i].Set(null, L("已上传", "Uploaded"));
            }
        }
    }

    static void Show(Control screen, Font font)
    {
        if (screen.HasNode("CloudDialog")) return;
        var shade = new ColorRect { Name = "CloudDialog", Theme = new Theme { DefaultFont = font }, Color = new Color(0, 0, 0, .72f),
            MouseFilter = Control.MouseFilterEnum.Stop, ZIndex = 100 };
        screen.AddChild(shade);
        shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var center = new CenterContainer();
        shade.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var panel = new PanelContainer { CustomMinimumSize = new(1506, 644) };
        var skin = Art("popup_vertical", 75);
        skin.ContentMarginLeft = skin.ContentMarginRight = 66;
        skin.ContentMarginTop = skin.ContentMarginBottom = 32;
        panel.AddThemeStyleboxOverride("panel", skin);
        center.AddChild(panel);
        var stack = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        stack.AddThemeConstantOverride("separation", 10);
        panel.AddChild(stack);
        var title = Text(Title, 38);
        title.AddThemeColorOverride("font_color", new Color("ffd15a"));
        title.AddThemeConstantOverride("outline_size", 6);
        var pair = new GridContainer { Columns = 4, SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter };
        pair.AddThemeConstantOverride("h_separation", 12);
        pair.AddThemeConstantOverride("v_separation", 12);
        var grid = new SlotGrid(pair, shade);
        var detail = Text("", 26);
        detail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detail.CustomMinimumSize = new(1080, 52);
        var meter = new ProgressBar
        {
            CustomMinimumSize = new(550, 10), SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
            ShowPercentage = false, Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        foreach (var (part, color) in new[] { ("background", "291d19"), ("fill", "ffd15a") })
        {
            var bar = new StyleBoxFlat { BgColor = new Color(color) };
            bar.SetCornerRadiusAll(5);
            meter.AddThemeStyleboxOverride(part, bar);
        }
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 16);
        stack.AddChild(title);
        stack.AddChild(pair);
        stack.AddChild(detail);
        stack.AddChild(meter);
        stack.AddChild(buttons);
        var close = Choice(L("返回", "Back"), true);
        var check = Choice(L("重新检查", "Check again"));
        var confirm = Choice(L("确认同步", "Sync"));
        buttons.AddChild(close);
        buttons.AddChild(check);
        buttons.AddChild(confirm);
        SyncManager.Comparison comparison = null;
        bool busy = false;
        grid.Changed += selected =>
        {
            comparison = selected;
            var plan = selected.Suggested;
            confirm.Disabled = plan.Conflict != SyncManager.Problem.None || (plan.Uploads + plan.Downloads == 0);
            confirm.Modulate = confirm.Disabled ? new Color(.65f,.65f,.65f) : Colors.White;
            confirm.Text = plan.Uploads == 0 && plan.Downloads > 0 ? L("确认下载", "Download") :
                plan.Downloads == 0 && plan.Uploads > 0 ? L("确认上传", "Upload") : L("确认同步", "Sync");
        };
        bool Alive() => GodotObject.IsInstanceValid(shade) && shade.IsInsideTree() && !shade.IsQueuedForDeletion();
        void Status(Result state)
        {
            grid.Enabled = false;
            detail.Show();
            detail.Text = Message(state);
            check.Visible = state is Result.Error or Result.Changed or Result.Conflict or Result.Identical or Result.Uploaded;
            confirm.Hide();
            close.Show();
        }
        async Task Compare()
        {
            if (busy) return;
            busy = true;
            check.Hide();
            confirm.Hide();
            comparison = null;
            grid.Enabled = false;
            detail.Show();
            grid.Cloud(null, L("正在检查", "Checking"));
            detail.Text = L("正在比较存档", "Comparing saves");
            var result = await SyncManager.CompareAsync(details: true);
            if (!Alive()) return;
            busy = false;
            Status(result.status);
            comparison = result.comparison;
            if (comparison == null)
            {
                grid.Cloud(null, L("未获取", "Unavailable"));
                return;
            }
            detail.Hide();
            check.Hide();
            confirm.Show();
            grid.Show(comparison);
        }
        async Task ReadPhone()
        {
            try
            {
                var info = await SyncManager.PhoneSlotsAsync();
                if (Alive() && comparison == null) grid.Phone(info);
            }
            catch { if (Alive()) grid.Phone(null, L("读取失败", "Unavailable")); }
        }
        close.Pressed += () => shade.QueueFree();
        check.Pressed += async () => await Compare();
        confirm.Pressed += async () =>
        {
            if (busy || grid.Dragging || comparison == null || confirm.Disabled || !screen.IsVisibleInTree()) return;
            grid.Enabled = false;
            detail.Show();
            busy = true;
            confirm.Hide();
            close.Hide();
            meter.MaxValue = comparison.Suggested.Uploads + comparison.Suggested.Downloads;
            meter.Value = 0;
            meter.Show();
            bool transferring = true;
            void Display(SyncManager.TransferProgress update)
            {
                if (!transferring || !Alive()) return;
                var phase = update.Stage switch
                {
                    SyncManager.TransferStage.Downloading => L("正在下载", "Downloading"),
                    SyncManager.TransferStage.Uploading => L("正在上传", "Uploading"),
                    SyncManager.TransferStage.Verifying => L("正在校验", "Verifying"),
                    _ => L("正在检查", "Checking")
                };
                meter.Value = update.Completed;
                detail.Text = $"{phase}  {update.Completed}/{update.Total}";
            }
            Display(new(SyncManager.TransferStage.Checking, 0, (int)meter.MaxValue));
            var result = await SyncManager.SyncAsync(comparison, new Progress<SyncManager.TransferProgress>(Display));
            transferring = false;
            if (!Alive()) return;
            meter.Hide();
            if (result == Result.Ready)
            {
                detail.Text = L("正在载入", "Loading");
                result = await ApplyDownload(screen);
                if (!Alive()) return;
            }
            busy = false;
            if (result is Result.Uploaded or Result.Applied) grid.Finish(comparison.Suggested);
            comparison = null;
            Status(result);
        };
        async Task ResumeDownload()
        {
            busy = true;
            Status(Result.Ready);
            close.Hide();
            var result = await ApplyDownload(screen);
            if (!Alive()) return;
            busy = false;
            Status(result);
            if (result == Result.Applied) await ReadPhone();
        }
        void Dismiss() { if (!screen.IsVisibleInTree()) shade.QueueFree(); }
        shade.TreeExiting += () => screen.VisibilityChanged -= Dismiss;
        screen.VisibilityChanged += Dismiss;
        grid.Phone(null, L("正在读取", "Loading"));
        _ = ReadPhone();
        if (SyncManager.Pending || !SyncManager.Paired)
        {
            if (SyncManager.Pending) _ = ResumeDownload();
            else
            {
                grid.Cloud(null, L("未配对", "Not paired"));
                Status(Result.Unpaired);
            }
        }
        else if (SyncManager.LastImport is Result.Conflict or Result.Error)
        {
            grid.Cloud(null, L("上次未载入", "Import failed"));
            Status(SyncManager.LastImport.Value);
        }
        else _ = Compare();
    }
}
