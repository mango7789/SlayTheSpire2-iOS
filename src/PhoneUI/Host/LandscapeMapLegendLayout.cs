using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using STS2Mobile.Platform;

namespace STS2Mobile.GameHost;

/// <summary>
/// Phone-sized landscape Spire Map layout: replaces the always-open legend sidebar with a collapsible
/// Legend drawer matching portrait so the map fills the screen, enlarges map room nodes with
/// non-overlapping touch hit pads, and keeps drawing tools and Back clear of the notch and Home indicator.
/// </summary>
internal sealed class LandscapeMapLegendLayout
{
    public const string LegendPillName = "LandscapeLegendPill";
    private const int LegendPillFontSize = 32;

    private static readonly Color PillFillColor = new(24f / 255f, 37f / 255f, 45f / 255f, 0.94f);
    private static readonly Color PillBorderColor = new(118f / 255f, 146f / 255f, 162f / 255f, 0.9f);
    private static readonly Color PillTextColor = new(239f / 255f, 200f / 255f, 81f / 255f, 1f);

    private readonly Dictionary<ulong, PortraitControlSnapshot> _snapshots = new();
    private readonly Dictionary<ulong, (ulong First, int Count, float ShortEdge)> _pointLayouts = new();
    private readonly HashSet<ulong> _scaledPoints = new();
    private readonly HashSet<ulong> _hitTargets = new();
    private readonly HashSet<ulong> _hitHolders = new();
    private readonly Dictionary<ulong, (bool HadOverride, int Size)> _fontSizes = new();
    private readonly Dictionary<ulong, (bool HadOverride, int Size)[]> _richFontSizes = new();
    private readonly Dictionary<ulong, (int Min, int Max)> _fontLimits = new();
    private ulong _mapId;
    private bool _legendOpen;
    private bool _wasMapVisible;
    private (ulong Id, TextureRect.StretchModeEnum Mode)? _legendStretch;

    public static Button? LegendPill(Control map) =>
        map.GetNodeOrNull<Button>(LegendPillName) is { } pill && GodotObject.IsInstanceValid(pill) ? pill : null;

    public float LegendSpace
    {
        get
        {
            if (_mapId == 0 || GodotObject.InstanceFromId(_mapId) is not Control map ||
                !GodotObject.IsInstanceValid(map) || !map.IsVisibleInTree() ||
                map.GetNodeOrNull<Control>("%MapLegend") is not { } legend)
                return 0f;
            if (map.GetWindow() is { } win && GodotObject.IsInstanceValid(win))
            {
                LandscapeSafeBounds safe = LandscapeSafeArea.Measure(win);
                if (safe.IsDesktopSized) return 0f;
                LandscapeMapLegendMetrics m = LandscapeLayoutMath.ComputeMapLegend(
                    safe, LandscapeLayoutMath.TopBarHeight, legend.Size.X, OriginalHeight(legend));
                return legend.Size.X * m.DrawerScale + LandscapeLayoutMath.TopBarGroupGap;
            }
            return legend.Size.X * LandscapeLayoutMath.MapLegendMaxScale + LandscapeLayoutMath.TopBarGroupGap;
        }
    }

    public void Track(Control map, Action queueApply)
    {
        if (_mapId == map.GetInstanceId()) return;
        _mapId = map.GetInstanceId();
        // The map can resize while hidden. Its points follow the centre even when the marker is already visible.
        map.GetNodeOrNull<Control>("TheMap/MapMarker")?.SetAnchorsPreset(Control.LayoutPreset.Center);
        map.VisibilityChanged += queueApply;
    }

    public void Apply(Window root, float topBarHeight)
    {
        if (_mapId == 0 || GodotObject.InstanceFromId(_mapId) is not Control map ||
            !GodotObject.IsInstanceValid(map) || !map.IsInsideTree())
            return;
        if (map.Size.X <= map.Size.Y) return;
        ApplyMap(map, LandscapeSafeArea.Measure(root), topBarHeight);
    }

    public void OnProcessFrame(Window root, float topBarHeight)
    {
        if (_mapId == 0 || GodotObject.InstanceFromId(_mapId) is not Control map ||
            !GodotObject.IsInstanceValid(map) || !map.IsInsideTree())
            return;

        bool visible = map.IsVisibleInTree();
        if (!visible)
        {
            if (_wasMapVisible)
            {
                _wasMapVisible = false;
                _legendOpen = false;
            }
            return;
        }
        if (!_wasMapVisible)
        {
            _wasMapVisible = true;
            _legendOpen = false;
        }
        if (map.Size.X <= map.Size.Y) return;
        ApplyMap(map, LandscapeSafeArea.Measure(root), topBarHeight);
    }

    public void Restore()
    {
        LandscapeSafeArea.RemoveHitPads(_hitTargets, _hitHolders);
        LandscapeSafeArea.RestoreFontSizes(_fontSizes);
        LandscapeSafeArea.RestoreRichFontSizes(_richFontSizes);
        LandscapeSafeArea.RestoreFontLimits(_fontLimits);

        foreach (ulong id in _scaledPoints)
            if (GodotObject.InstanceFromId(id) is Control point && GodotObject.IsInstanceValid(point))
                point.Scale = Vector2.One;
        _scaledPoints.Clear();
        _pointLayouts.Clear();

        if (_mapId != 0 && GodotObject.InstanceFromId(_mapId) is Control map && GodotObject.IsInstanceValid(map))
        {
            if (map.GetNodeOrNull<Button>(LegendPillName) is { } pill)
                pill.Visible = false;
        }

        foreach ((ulong id, PortraitControlSnapshot snap) in _snapshots)
            if (GodotObject.InstanceFromId(id) is Control control && GodotObject.IsInstanceValid(control))
                snap.Restore(control);
        _snapshots.Clear();
        if (_legendStretch is { } stretch && GodotObject.InstanceFromId(stretch.Id) is TextureRect parchment && GodotObject.IsInstanceValid(parchment))
            parchment.StretchMode = stretch.Mode;
        _legendStretch = null;
        _legendOpen = false;
        _wasMapVisible = false;
    }

    public void Detach()
    {
        Restore();
        _mapId = 0;
    }

    public void PruneDead()
    {
        LandscapeSafeArea.PruneSnapshots(_snapshots);
        _scaledPoints.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        _hitTargets.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        _hitHolders.RemoveWhere(id => !GodotObject.IsInstanceIdValid(id));
        foreach (ulong id in _fontSizes.Keys.Where(k => !GodotObject.IsInstanceIdValid(k)).ToList()) _fontSizes.Remove(id);
        foreach (ulong id in _richFontSizes.Keys.Where(k => !GodotObject.IsInstanceIdValid(k)).ToList()) _richFontSizes.Remove(id);
        foreach (ulong id in _fontLimits.Keys.Where(k => !GodotObject.IsInstanceIdValid(k)).ToList()) _fontLimits.Remove(id);
        foreach (ulong id in _pointLayouts.Keys.Where(k => !GodotObject.IsInstanceIdValid(k)).ToList())
            _pointLayouts.Remove(id);
        if (_mapId != 0 && !GodotObject.IsInstanceIdValid(_mapId)) _mapId = 0;
    }

    private void ApplyMap(Control map, LandscapeSafeBounds safe, float topBarHeight)
    {
        if (map.GetNodeOrNull<Control>("%MapLegend") is { } legend && legend.Size.X > 0f)
        {
            float legendHeight = OriginalHeight(legend);
            LandscapeMapLegendMetrics metrics;
            if (safe.IsDesktopSized)
                metrics = new(0, 0, 0, 0, legend.Position.X, legend.Position.Y, 1f);
            else
            {
                metrics = LandscapeLayoutMath.ComputeMapLegend(safe, topBarHeight, legend.Size.X, legendHeight);
                Button pill = EnsureLegendPill(map, metrics);
                pill.Visible = true;
                pill.Size = new Vector2(metrics.PillWidth, metrics.PillHeight);
                pill.Position = new Vector2(metrics.PillX, metrics.PillY);
                LandscapeSafeArea.EnsureHitPad(pill, Math.Max(metrics.PillWidth, safe.TouchTarget), safe.TouchTarget, _hitTargets, _hitHolders);
                legend.Visible = _legendOpen;
                if (_legendOpen)
                {
                    legend.PivotOffset = Vector2.Zero;
                    legend.Scale = Vector2.One * metrics.DrawerScale;
                    legend.Position = new Vector2(metrics.DrawerX, metrics.DrawerY);
                    if (legend.Modulate.A < 0.99f)
                        legend.Modulate = new Color(legend.Modulate.R, legend.Modulate.G, legend.Modulate.B, 1f);
                }
            }
            if (legend.Visible)
            {
                if (legend is TextureRect background)
                {
                    _legendStretch ??= (background.GetInstanceId(), background.StretchMode);
                    background.StretchMode = TextureRect.StretchModeEnum.Scale;
                }
                SpreadLegendRows(legend, metrics, legendHeight, LandscapeLayoutMath.MapLegendBottom(safe), safe.TouchTarget, Capture);
            }
        }

        UpdateMapPoints(map, safe);
        if (!safe.IsDesktopSized) MapRouteContrast.Apply(map);

        if ((!safe.IsDesktopSized || safe.TouchTarget > 60f) &&
            map.GetNodeOrNull<Control>("%DrawingTools") is { } tools && tools.IsVisibleInTree())
        {
            Capture(tools, captureVisible: false);
            float toolsScale = Math.Clamp(safe.TouchTarget / 84f, 1.1f, 1.45f);
            tools.PivotOffset = new Vector2(0f, tools.Size.Y);
            tools.Scale = Vector2.One * toolsScale;
            Rect2 drawn = tools.GetGlobalRect();
            Vector2 shift = new(safe.Left + 20f - drawn.Position.X, safe.Bottom - 12f - drawn.End.Y);
            if (shift.LengthSquared() > 0.25f) tools.GlobalPosition += shift;
        }

        if (map.GetNodeOrNull<Control>("%ShareButton") is { } share && share.IsVisibleInTree())
        {
            float lift = share.GetGlobalRect().End.Y - safe.Bottom;
            if (safe.IsDesktopSized && lift > 0.5f)
            {
                Capture(share, captureVisible: false);
                share.GlobalPosition -= new Vector2(0f, lift);
            }
            LandscapeSafeArea.EnsureHitPad(share, 0f, safe.TouchTarget, _hitTargets, _hitHolders, bottomLimit: safe.Bottom);
            if (safe.IsDesktopSized) return;
            Capture(share, captureVisible: false);
            // A longer word than "Share" widens the button to the left, away from the screen's corner.
            if (share.GetNodeOrNull<Control>("%Label") is { } shareLabel)
                LandscapeSafeArea.EnsureReadableLabel(shareLabel, _fontSizes, _richFontSizes, _fontLimits, safe.ReadableFontUnits);
            PlaceShare(map, share, new Vector2(safe.Right, safe.Bottom));
        }
    }

    private float OriginalHeight(Control legend)
    {
        var snap = Capture(legend, captureVisible: true);
        return snap.InitialOffsetBottom - snap.InitialOffsetTop;
    }

    private void UpdateMapPoints(Control map, LandscapeSafeBounds safe)
    {
        if (map.GetNodeOrNull<Control>("TheMap/Points") is not { } points) return;
        int count = points.GetChildCount();
        ulong first = count > 0 ? points.GetChild(0).GetInstanceId() : 0;
        ulong id = map.GetInstanceId();
        float shortEdge = MathF.Round(safe.ShortEdgePoints);
        if (_pointLayouts.TryGetValue(id, out (ulong First, int Count, float ShortEdge) known) &&
            known.First == first && known.Count == count && MathF.Abs(known.ShortEdge - shortEdge) < 1f)
            return;
        _pointLayouts[id] = (first, count, shortEdge);

        var rooms = new List<Control>();
        var obstacles = new List<(float Left, float Top, float Right, float Bottom)>();
        foreach (Control point in points.GetChildren().OfType<Control>())
        {
            if (point.IsQueuedForDeletion()) continue;
            string name = point.GetType().Name;
            if (name == "NNormalMapPoint") rooms.Add(point);
            else if (name.EndsWith("MapPoint", StringComparison.Ordinal))
            {
                Rect2 r = point.GetRect();
                obstacles.Add((r.Position.X, r.Position.Y, r.End.X, r.End.Y));
            }
        }

        var centres = rooms.Select(p =>
        {
            Vector2 c = p.Position + p.PivotOffset;
            return (c.X, c.Y);
        }).ToList();

        float pointScale = LandscapeLayoutMath.MapPointScaleFor(safe);
        for (int i = 0; i < rooms.Count; i++)
        {
            Control point = rooms[i];
            float half = LandscapeLayoutMath.ComputeMapNodeHitHalf(centres[i], centres, i, obstacles, safe.TouchTarget);
            if (!safe.IsDesktopSized)
            {
                point.Scale = Vector2.One * pointScale;
                _scaledPoints.Add(point.GetInstanceId());
            }
            if (half * 2f > Math.Max(point.Size.X, point.Size.Y) * pointScale + 1f)
                LandscapeSafeArea.EnsureHitPad(point, half * 2f, half * 2f, _hitTargets, _hitHolders);
        }
    }

    internal static void PlaceShare(Control map, Control share, Vector2 safeEnd)
    {
        Rect2 button = share.GetGlobalRect();
        if (PhoneHitArea.Of(share) is { } pad) button = button.Merge(pad.GetGlobalRect());
        Vector2 delta = safeEnd - new Vector2(16f, 12f) - button.End;
        if (map.GetNodeOrNull<Control>("%MapLegend") is { } legend && legend.IsVisibleInTree())
        {
            Rect2 drawer = legend.GetGlobalRect().Grow(12f);
            if (drawer.Intersects(new Rect2(button.Position + delta, button.Size)))
                delta.X = drawer.Position.X - button.End.X;
        }
        if (delta.LengthSquared() > 0.25f) share.GlobalPosition += delta;
    }

    private Button EnsureLegendPill(Control map, LandscapeMapLegendMetrics metrics)
    {
        if (map.GetNodeOrNull<Button>(LegendPillName) is { } existing)
        {
            existing.CustomMinimumSize = new Vector2(metrics.PillWidth, metrics.PillHeight);
            return existing;
        }
        var style = new StyleBoxFlat
        {
            BgColor = PillFillColor,
            BorderColor = PillBorderColor,
            BorderWidthLeft = 2, BorderWidthTop = 2, BorderWidthRight = 2, BorderWidthBottom = 2,
            CornerRadiusTopLeft = 40, CornerRadiusTopRight = 40, CornerRadiusBottomLeft = 40, CornerRadiusBottomRight = 40,
        };
        var pill = new Button
        {
            Name = LegendPillName,
            CustomMinimumSize = new Vector2(metrics.PillWidth, metrics.PillHeight),
            Size = new Vector2(metrics.PillWidth, metrics.PillHeight),
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        foreach (string state in new[] { "normal", "hover", "pressed", "focus", "disabled" })
            pill.AddThemeStyleboxOverride(state, style);

        var header = map.GetNodeOrNull<Label>("MapLegend/Header");
        var label = new Label
        {
            Name = "PillLabel",
            Text = header?.Text ?? "",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        label.AddThemeColorOverride("font_color", PillTextColor);
        label.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.65f));
        label.AddThemeConstantOverride("outline_size", 8);
        label.AddThemeFontSizeOverride("font_size", LegendPillFontSize);
        // The localized game label resolves CJK fallback fonts.
        if (header != null)
            label.AddThemeFontOverride("font", header.LabelSettings?.Font ?? header.GetThemeFont("font"));
        pill.AddChild(label);
        pill.Pressed += () =>
        {
            _legendOpen = !_legendOpen;
            PhoneHaptics.LightTap();
        };
        map.AddChild(pill);
        return pill;
    }

    /// <summary>
    /// Holding a Legend row highlights its rooms. The rows touch each other, so they grow into the free height under the
    /// drawer, and the parchment behind them stretches to match.
    /// </summary>
    internal static void SpreadLegendRows(Control legend, LandscapeMapLegendMetrics metrics, float legendHeight,
        float legendBottom, float target, Func<Control, bool, PortraitControlSnapshot> capture)
    {
        if (legend.GetNodeOrNull<Control>("LegendItems") is not { } items) return;
        Control[] rows = items.GetChildren().OfType<Control>().Where(row => row.Visible).ToArray();
        if (rows.Length == 0) return;
        float baseHeight = capture(rows[0], false).InitialCustomMinimumSize.Y;
        float rowHeight = LandscapeLayoutMath.ComputeMapLegendRowHeight(metrics, legendHeight, baseHeight, rows.Length, legendBottom, target);
        foreach (Control row in rows)
        {
            PortraitControlSnapshot rowSnap = capture(row, false);
            row.CustomMinimumSize = new Vector2(rowSnap.InitialCustomMinimumSize.X, rowHeight);
        }
        legend.Size = new Vector2(legend.Size.X, legendHeight + rows.Length * (rowHeight - baseHeight));
    }

    private PortraitControlSnapshot Capture(Control control, bool captureVisible)
    {
        ulong id = control.GetInstanceId();
        if (_snapshots.TryGetValue(id, out PortraitControlSnapshot? existing))
        {
            if (captureVisible && !existing.CaptureVisible) existing.RecordInitialVisibility(control.Visible);
            return existing;
        }
        var created = new PortraitControlSnapshot(control, captureVisible);
        _snapshots[id] = created;
        return created;
    }
}
