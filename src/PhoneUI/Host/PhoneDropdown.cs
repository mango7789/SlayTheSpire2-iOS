using Godot;
using System.Reflection;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using STS2Mobile.Platform;

namespace STS2Mobile.GameHost;

// NDropdownPositioner moves the parent to the current settings row every frame.
// Reposition only the child, after the game has moved its parent.
internal sealed class PhoneDropdown
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static FieldInfo Field(string name) => typeof(NDropdownContainer).GetField(name, Flags)
        ?? throw new MissingFieldException(nameof(NDropdownContainer), name);
    private static readonly FieldInfo MaxHeight = Field("_maxHeight");
    private static readonly FieldInfo Items = Field("_dropdownItems");
    private static readonly FieldInfo Target = Field("_targetDragPos");
    private static readonly FieldInfo Bottom = Field("_scrollLimitBottom");
    private static readonly FieldInfo Dragging = Field("_isDragging");
    private readonly HashSet<ulong> _open = new();
    private readonly HashSet<ulong> _pending = new();
    private float _origin;

    public void Track(NDropdownContainer popup)
    {
        ulong id = popup.GetInstanceId();
        void Changed()
        {
            if (popup.IsVisibleInTree())
            {
                _open.Add(id);
                _pending.Add(id);
            }
            else
            {
                _open.Remove(id);
                _pending.Remove(id);
            }
        }
        popup.VisibilityChanged += Changed;
        popup.TreeExiting += () =>
        {
            _open.Remove(id);
            _pending.Remove(id);
            popup.VisibilityChanged -= Changed;
        };
        Changed();
    }

    // Settings populate their entries lazily. Use the trigger's actual font and
    // row height after population, before querying the list's scroll bounds.
    private static bool StyleSettings(NDropdownContainer popup, Control row)
    {
        if (row.GetParent()?.GetType().Name is not ("NResolutionDropdown" or "NLanguageDropdown") ||
            row.GetNodeOrNull<Label>("CurrentOption/Label") is not { } current) return true;
        var list = List(popup);
        if (list.GetChildCount() == 0) return false;
        if (current.Size.X < 1 || current.Size.Y < 1) return false;
        // Long translated names must never widen the trigger or its hit area.
        const int width = 320;
        popup.ClipContents = true;
        popup.CustomMinimumSize = new(0, 0);
        popup.Size = new(width, popup.Size.Y);
        list.GrowVertical = Control.GrowDirection.End;
        list.AnchorLeft = 0;
        list.AnchorRight = 1;
        list.OffsetLeft = list.OffsetRight = 0;
        list.CustomMinimumSize = new(width, 0);
        if (popup.GetNodeOrNull<Control>("Scrollbar") is { } bar)
        {
            bar.PivotOffset = new(bar.Size.X, 0);
            bar.Scale = new(0.26f, 1);
        }
        int size = current.GetThemeFontSize("font_size");
        float height = current.Size.Y;
        foreach (var option in list.GetChildren().OfType<Control>())
        {
            option.SizeFlagsHorizontal = Control.SizeFlags.Fill;
            option.CustomMinimumSize = new(width, height);
            option.Size = new(width, height);
            if (option.GetNodeOrNull<Label>("Label") is { } label)
            {
                label.AddThemeFontOverride("font", current.GetThemeFont("font"));
                label.AddThemeFontSizeOverride("font_size", size);
                label.HorizontalAlignment = current.HorizontalAlignment;
                label.VerticalAlignment = current.VerticalAlignment;
            }
            if (option.GetNodeOrNull<RichTextLabel>("RichLabel") is { } rich)
            {
                // Keep the fonts shipped for each writing system.
                int points = size;
                var font = rich.GetThemeFont("normal_font");
                var name = rich.GetParsedText();
                // Language names use their own script even when the UI locale differs.
                if (option is NLanguageDropdownItem language &&
                    name.Any(ch => char.IsLetter(ch) && !font.HasChar(ch)) &&
                    FontManager.GetSubstituteFont(language.LanguageCode, FontType.Regular) is { } local)
                {
                    font = local;
                    rich.AddThemeFontOverride("normal_font", font);
                }
                while (points > 18 && font.GetStringSize(name, fontSize: points).X > width - 32) points--;
                rich.AutowrapMode = TextServer.AutowrapMode.Off;
                rich.FitContent = false;
                rich.ScrollActive = false;
                rich.CustomMinimumSize = Vector2.Zero;
                rich.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
                rich.Set("MaxFontSize", points);
                foreach (string key in LandscapeSafeArea.RichFontSizeNames)
                    rich.AddThemeFontSizeOverride(key, points);
            }
        }
        popup.RefreshLayout();
        popup.Size = new(width, popup.Size.Y);
        if (row.GetParent()?.GetType().Name == "NLanguageDropdown") Move(popup, 0);
        return true;
    }

    public void Fit(Window window)
    {
        if (_open.Count == 0) return;
        var safe = LandscapeSafeArea.Measure(window);
        foreach (ulong id in _open)
        {
            if (GodotObject.InstanceFromId(id) is not NDropdownContainer popup ||
                !popup.IsNodeReady() || !popup.IsVisibleInTree() ||
                popup.GetParent() is not Control row) continue;
            if (_pending.Contains(id) && StyleSettings(popup, row)) _pending.Remove(id);
            var parent = row.GetGlobalTransformWithCanvas();
            float sy = popup.GetGlobalTransformWithCanvas().Y.Length();
            if (sy < 0.01f || parent.X.Length() < 0.01f) continue;
            float top = safe.Top + 8, bottom = safe.Bottom - 8;
            float rowTop = parent.Origin.Y, rowBottom = rowTop + 64 * parent.Y.Length();
            float desired = Math.Min(600, Math.Max(1, (float)Content.GetValue(popup)!));
            float preferred = desired * sy;
            var (up, room) = PhoneMetrics.Popup(top, bottom, rowTop, rowBottom, preferred);
            if (room < 1) continue;
            float height = room >= preferred ? desired : MathF.Floor(room / sy);
            bool languages = row.GetParent()?.GetType().Name == "NLanguageDropdown";
            if (languages && height >= 64) height = MathF.Floor(height / 64) * 64;
            if (MathF.Abs((float)MaxHeight.GetValue(popup)! - height) >= 0.5f)
            {
                MaxHeight.SetValue(popup, height);
                float positionBeforeResize = Current(popup);
                popup.RefreshLayout();
                Move(popup, languages ? MathF.Round(positionBeforeResize / 64) * 64 : positionBeforeResize);
            }
            float y = up ? rowTop - popup.Size.Y * sy : rowBottom;
            float center = parent.Origin.X + row.Size.X * parent.X.Length() / 2;
            float x = Math.Clamp(center - popup.Size.X * popup.GetGlobalTransformWithCanvas().X.Length() / 2, safe.Left, Math.Max(safe.Left,
                safe.Right - popup.Size.X * popup.GetGlobalTransformWithCanvas().X.Length()));
            var position = parent.AffineInverse() * new Vector2(x, Math.Clamp(y, top, Math.Max(top, bottom - popup.Size.Y * sy)));
            if (!popup.Position.IsEqualApprox(position)) popup.Position = position;
        }
    }

    private static readonly FieldInfo Content = Field("_contentHeight");
    private static Control List(NDropdownContainer popup) => (Control)Items.GetValue(popup)!;
    private static float Current(NDropdownContainer popup) => List(popup).Position.Y;
    private static float Limit(NDropdownContainer popup) => (float)Bottom.GetValue(popup)!;
    public void Begin(NDropdownContainer popup) => _origin = Current(popup);
    public void Scroll(NDropdownContainer popup, float travel)
    {
        // Absolute displacement avoids double counting the emulated mouse motion.
        Dragging.SetValue(popup, false);
        Move(popup, _origin, travel);
    }
    private static void Move(NDropdownContainer popup, float origin, float travel = 0)
    {
        Control list = List(popup);
        var point = list.Position;
        point.Y = PhoneMetrics.Drag(origin, travel, popup.GetGlobalTransformWithCanvas().Y.Length(), Limit(popup));
        Target.SetValue(popup, point);
        list.Position = point;
    }
}
