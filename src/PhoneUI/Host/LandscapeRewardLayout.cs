using System;
using System.Collections.Generic;
using Godot;
using STS2Mobile.Platform;

namespace STS2Mobile.GameHost;

internal sealed class LandscapeRewardLayout
{
    internal const float AlternativesTop = 344f;
    private const float MaxReadingScale = 1.18f;
    private const float OuterMargin = 32f;
    private readonly Dictionary<ulong, RewardScreen> _screens = new();

    private static float ReadingScaleFor(LandscapeSafeBounds safe) =>
        LandscapeLayoutMath.ScaleForPhone(1.0f, MaxReadingScale, safe.PhoneScaleFactor);

    internal static float ButtonHeight(LandscapeSafeBounds safe) =>
        MathF.Round(LandscapeLayoutMath.ScaleForPhone(78f, 100f, safe.PhoneScaleFactor));

    public void Track(Node node)
    {
        if (node is not Control screen) return;
        if (_screens.Count > 0 && screen.GetType().Name == "NHoverTipSet")
        {
            // The game adds the set to the tree before assigning its owner and laying out the columns.
            Callable.From(() => TrackTip(screen)).CallDeferred();
            return;
        }
        if (screen.GetType().FullName != PortraitBetweenLayout.CardRewardTypeName) return;
        ulong id = screen.GetInstanceId();
        if (_screens.ContainsKey(id)) return;
        var reward = new RewardScreen(screen, () => _screens.Remove(id));
        _screens.Add(id, reward);
        screen.TreeExiting += reward.OnTreeExiting;
        // Apply before AfterOverlayOpened starts its opening tweens so cards and banner never jolt on frame 1.
        if (screen.IsNodeReady())
        {
            if (!SafeAreaCanvas.IsPortrait) reward.Apply();
        }
        else
        {
            screen.Connect(Node.SignalName.Ready, Callable.From(() =>
            {
                if (!SafeAreaCanvas.IsPortrait && GodotObject.IsInstanceValid(screen) && screen.IsInsideTree())
                    reward.Apply();
            }), (uint)GodotObject.ConnectFlags.OneShot);
        }
    }

    private void TrackTip(Control set)
    {
        if (!GodotObject.IsInstanceValid(set) || !set.IsInsideTree() || set.IsQueuedForDeletion() ||
            set.Get("_owner").AsGodotObject() is not Control owner || owner.GetParent() is not Control row ||
            row.Name != "CardRow" || row.GetParent()?.GetParent() is not Control screen ||
            !_screens.TryGetValue(screen.GetInstanceId(), out RewardScreen? reward) ||
            owner.GetNodeOrNull<Control>("%Hitbox") is not { } hitbox) return;
        reward.SetTip(set, hitbox);
    }

    public void Apply()
    {
        foreach (RewardScreen reward in _screens.Values) reward.Apply();
    }

    public void Restore()
    {
        foreach (RewardScreen reward in _screens.Values) reward.Restore();
    }

    public void Detach()
    {
        foreach (RewardScreen reward in _screens.Values) reward.Detach();
        _screens.Clear();
    }

    private sealed class RewardScreen(Control screen, Action remove)
    {
        private readonly HashSet<ulong> _liftedBanners = new();
        private Control? _row;
        private Control? _banner;
        private Control? _title;
        private Control? _tips, _hitbox;
        private (LandscapeSafeBounds Safe, Vector2 Title, int Offers) _geometry;
        private Vector2 _rowScale;
        private float _rowLeft, _rowRight;
        private float _rowTop, _rowBottom;
        private Vector2 _titleScale, _titlePivot;

        public void OnTreeExiting()
        {
            Detach();
            remove();
        }

        public void Detach()
        {
            Restore();
            if (GodotObject.IsInstanceValid(screen)) screen.TreeExiting -= OnTreeExiting;
        }

        public void Apply()
        {
            if (!GodotObject.IsInstanceValid(screen) || !screen.IsNodeReady() || !screen.IsVisibleInTree() || screen.Size.X <= screen.Size.Y) return;
            Window? win = screen.GetWindow();
            LandscapeSafeBounds safe = win != null ? LandscapeSafeArea.Measure(win) : default;
            if (win != null && safe.IsDesktopSized)
            {
                if (_row != null) Restore();
                return;
            }
            if (_row == null)
            {
                if (screen.GetNodeOrNull<Control>("UI/CardRow") is not { } row ||
                    screen.GetNodeOrNull<Control>("UI/Banner") is not { } banner ||
                    banner.GetNodeOrNull<Control>("Label") is not { } title) return;
                _row = row;
                _banner = banner;
                _title = title;
                _rowScale = row.Scale;
                _rowLeft = row.OffsetLeft;
                _rowRight = row.OffsetRight;
                _rowTop = row.OffsetTop;
                _rowBottom = row.OffsetBottom;
                _titleScale = title.Scale;
                _titlePivot = title.PivotOffset;
            }

            if (!GodotObject.IsInstanceValid(_row) || !GodotObject.IsInstanceValid(_banner) || !GodotObject.IsInstanceValid(_title)) return;
            int offers = 0;
            foreach (Node child in _row.GetChildren())
                if (!child.IsQueuedForDeletion()) offers++;
            if (offers == 0) return;
            var geometry = (safe, _title!.Size, offers);
            if (geometry == _geometry)
            {
                if (_tips != null) AlignTip();
                return;
            }
            float width = safe.Width - 2f * OuterMargin;
            if (width <= 0f) return;

            float readingScale = ReadingScaleFor(safe);
            // The game spaces reward centers 350 units apart. Include the selected card's 328-unit outline.
            float rowWidth = (350f * (offers - 1) + 328f) * _rowScale.X;
            if (rowWidth <= 0f) return;
            // Leave one column beside the entire offer. Its position cannot depend on the pending selection.
            float tipWidth = Math.Min(470f, width * 0.23f);
            float reserve = offers >= 4 ? tipWidth : 0f;
            Vector2 scale = _rowScale * Math.Min(readingScale, (width - reserve) / rowWidth);
            float spare = width - rowWidth * scale.X / _rowScale.X;
            float shift = safe.CenterX - screen.Size.X / 2f - Math.Max(0f, reserve - spare / 2f);
            _row.OffsetLeft = _rowLeft + shift;
            _row.OffsetRight = _rowRight + shift;
            if (_row.Scale != scale) _row.Scale = scale;

            // The selected card's outline is 450 units tall before scaling.
            float lift = Math.Max(0f, _rowTop + 225f * scale.Y + 16f - AlternativesTop);
            if (_row.OffsetTop != _rowTop - lift) _row.OffsetTop = _rowTop - lift;
            if (_row.OffsetBottom != _rowBottom - lift) _row.OffsetBottom = _rowBottom - lift;

            Control titleLabel = _title!;
            Vector2 pivot = titleLabel.Size * 0.5f;
            Vector2 titleScale = _titleScale * readingScale;
            if (titleLabel.PivotOffset != pivot) titleLabel.PivotOffset = pivot;
            if (titleLabel.Scale != titleScale) titleLabel.Scale = titleScale;
            // Reserve room for the full localized title above the selected card at its largest hover size.
            float titleBottom = -PortraitBetweenLayout.BannerTopOffset + titleLabel.Position.Y +
                pivot.Y + (titleLabel.Size.Y - pivot.Y) * titleScale.Y;
            float cardTop = _rowTop - lift - 225f * scale.Y;
            PortraitBetweenLayout.LiftBanner(_banner, screen.Size, Math.Max(0f, titleBottom + 18f - cardTop), _liftedBanners);
            _geometry = geometry;
            AlignTip();
        }

        public void SetTip(Control set, Control hitbox)
        {
            _tips = set;
            _hitbox = hitbox;
            if (_row != null && !SafeAreaCanvas.IsPortrait) AlignTip();
        }

        private void AlignTip()
        {
            if (_row == null || !GodotObject.IsInstanceValid(_tips) || !_tips!.IsInsideTree() || _tips.IsQueuedForDeletion() ||
                !GodotObject.IsInstanceValid(_hitbox) || !_hitbox!.IsInsideTree() || !_tips.IsVisibleInTree()) return;
            var text = _tips.GetNodeOrNull<FlowContainer>("textHoverTipContainer");
            var cards = _tips.GetNodeOrNull<Control>("cardHoverTipContainer");
            if (text?.GetChildCount() == 0 || text is { Visible: false }) text = null;
            if (cards?.GetChildCount() == 0 || cards is { Visible: false }) cards = null;
            if (text != null) PhoneHoverTips.FitKeywordFlow(text);
            if (text == null && cards == null) return;

            LandscapeSafeBounds safe = _geometry.Safe;
            float first = safe.Right, last = safe.Left;
            foreach (Node child in _row.GetChildren())
            {
                if (child is not Control holder || holder.IsQueuedForDeletion() || !holder.IsVisibleInTree() ||
                    holder.GetNodeOrNull<Control>("%Hitbox") is not { } hit) continue;
                Rect2 bounds = hit.GetGlobalRect();
                // Include the hover outline before the game's scale tween finishes.
                float half = Math.Max(bounds.Size.X * 0.5f, 164f * _row.Scale.X);
                first = Math.Min(first, bounds.GetCenter().X - half);
                last = Math.Max(last, bounds.GetCenter().X + half);
            }

            const float gap = 12f;
            float leftRoom = first - safe.Left - OuterMargin - gap;
            float rightRoom = safe.Right - OuterMargin - last - gap;
            bool left = _hitbox.GetGlobalRect().GetCenter().X < safe.CenterX;
            if (Math.Abs(leftRoom - rightRoom) > 2f) left = leftRoom > rightRoom;
            float room = left ? leftRoom : rightRoom;
            float top = Math.Max(safe.Top + gap, LandscapeLayoutMath.RelicBandBottom + gap);
            float bottom = Math.Min(safe.Bottom, screen.Size.Y * 0.5f + AlternativesTop - 24f);
            float width = Math.Max(text?.Size.X ?? 0f, cards?.Size.X ?? 0f);
            float height = (text?.Size.Y ?? 0f) + (cards?.Size.Y ?? 0f);
            if (room <= 0f || width <= 0f || height <= 0f || bottom <= top + gap) return;
            float scale = Math.Min(PhoneHoverTips.PortraitTipScale, Math.Min(room / width, (bottom - top - gap) / height));
            float y = Math.Clamp(_hitbox.GetGlobalRect().Position.Y, top, Math.Max(top, bottom - height * scale - gap));
            float centre = left ? first - gap - width * scale / 2f : last + gap + width * scale / 2f;
            Place(text);
            Place(cards);

            void Place(Control? column)
            {
                if (column == null) return;
                column.Scale = Vector2.One * scale;
                column.GlobalPosition = new Vector2(centre - column.Size.X * scale * 0.5f, y);
                y += column.Size.Y * scale + gap;
            }
        }

        public void Restore()
        {
            if (_row == null) return;
            if (GodotObject.IsInstanceValid(_row))
            {
                _row.Scale = _rowScale;
                _row.OffsetLeft = _rowLeft;
                _row.OffsetRight = _rowRight;
                _row.OffsetTop = _rowTop;
                _row.OffsetBottom = _rowBottom;
            }
            if (GodotObject.IsInstanceValid(_title))
            {
                _title!.Scale = _titleScale;
                _title.PivotOffset = _titlePivot;
            }
            PortraitBetweenLayout.RestoreBanners(_liftedBanners);
            if (GodotObject.IsInstanceValid(_tips) && _tips!.IsInsideTree() && !_tips.IsQueuedForDeletion() &&
                GodotObject.IsInstanceValid(_hitbox) && _hitbox!.IsInsideTree() &&
                _tips.HasMethod("SetAlignmentForCardHolder"))
            {
                if (_tips.GetNodeOrNull<Control>("textHoverTipContainer") is { } text) text.Scale = Vector2.One;
                if (_tips.GetNodeOrNull<Control>("cardHoverTipContainer") is { } cards) cards.Scale = Vector2.One;
                _tips.Call("SetAlignmentForCardHolder", _hitbox.GetParent());
            }
            _geometry = default;
            _row = null;
            _banner = null;
            _title = null;
        }
    }
}
