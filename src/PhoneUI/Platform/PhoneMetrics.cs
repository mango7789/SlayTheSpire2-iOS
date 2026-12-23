namespace STS2Mobile.Platform;

public static class PhoneMetrics
{
    public static float Zoom { get; internal set; } = 1;
    public const float LegendWidth = 340, LegendHeight = 454;
    public static float LegendX(LandscapeSafeBounds safe) =>
        Math.Min(safe.CanvasWidth * 0.8f, safe.Right - LegendWidth - 12);

    // Original 220 x 90 button with the same 96-unit side inset as the
    // energy counter. Keep the bottom-right pile reachable below it.
    public static (float x, float y) EndTurn(float width, float height) =>
        (width - 316, height - 234);

    public static float StageShift(float height) => Math.Min(0, (height - 1096) * 0.5f);

    public static (float center, float scale, float row) InspectCard(LandscapeSafeBounds safe, float rowHeight)
    {
        // The native 2x preview spans -454 (energy icon) to +422 (frame).
        // Mirror the larger safe inset to center the entire visible stack.
        const float above = 454, below = 422, gap = 14;
        float margin = Math.Max(safe.Top, safe.CanvasHeight - safe.Bottom) + 10;
        float available = safe.CanvasHeight - 2 * margin - rowHeight - gap;
        float scale = Math.Min(1, available / (above + below));
        float height = (above + below) * scale + gap + rowHeight;
        float center = (safe.CanvasHeight - height) / 2 + above * scale;
        float row = center + below * scale + gap;
        return (center, scale, row);
    }

    public const int MenuPitch = 64;
    public static float MenuShift(LandscapeSafeBounds safe, int rows) =>
        Math.Min(0, safe.Bottom - 12 - rows * MenuPitch / 2f - safe.CanvasHeight / 2 - 294);

    // Leave room for the back button and a scrollbar outside the content.
    public static (int margin, int width) StatsGrid(LandscapeSafeBounds safe)
    {
        int width = Math.Min(1320, (int)(safe.Width - 448)) & ~1;
        return ((int)Math.Round((safe.Left + safe.Right - width) / 2), width);
    }

    public static float TimelineTop(LandscapeSafeBounds safe) =>
        Math.Min(920, safe.Bottom - 58 - Math.Max(16, (safe.TouchTarget - 58) / 2));


    // The right column starts 320 units before the panel's trailing inset.
    // Leave another 28 units for paginator arrows and the checkbox hit pad.
    public static (float x, float y) SettingsTip(float canvasWidth, float top,
        float bottom, float rowCenter, float width, float height,
        float? tickCenter = null, float touchTarget = 0)
    {
        float right = tickCenter is float x && height <= 150
            ? x - Math.Max(32, touchTarget / 2) - 24
            : canvasWidth / 2 + 530 - 12 - 320 - 28;
        return (right - width, Math.Clamp(rowCenter - height / 2, top + 8, Math.Max(top + 8, bottom - height - 8)));
    }

    // All arguments and results are in canvas units. Measure the trigger, never
    // the current popup rectangle, so recalculating cannot alternate directions.
    public static (bool up, float height) Popup(float top, float bottom,
        float rowTop, float rowBottom, float preferred)
    {
        float down = Math.Max(0, bottom - rowBottom);
        float up = Math.Max(0, rowTop - top);
        bool flip = down < preferred && up > down;
        return (flip, Math.Min(preferred, flip ? up : down));
    }

    public static (float x, float y) TextTip(LandscapeSafeBounds safe, float x, float y,
        float w, float h, float left, float top, float right, float bottom)
    {
        // Preserve the native placement unless the selected control is covered.
        if (x >= right || x + w <= left || y >= bottom || y + h <= top) return (x, y);
        const float gap = 8;
        float minX = safe.Left, maxX = Math.Max(minX, safe.Right - w);
        float minY = safe.Top, maxY = Math.Max(minY, safe.Bottom - h);
        float cx = Math.Clamp(x, minX, maxX), cy = Math.Clamp(y, minY, maxY);
        var best = (cx, cy);
        float distance = float.PositiveInfinity;
        void Try(float px, float py)
        {
            if (px < minX || px > maxX || py < minY || py > maxY) return;
            float delta = Math.Abs(px - x) + Math.Abs(py - y);
            if (delta < distance) { best = (px, py); distance = delta; }
        }
        Try(right + gap, cy);
        Try(left - gap - w, cy);
        Try(cx, top - gap - h);
        Try(cx, bottom + gap);
        return best;
    }

    public static float Drag(float origin, float travel, float scale, float limit) =>
        Math.Clamp(origin + travel / Math.Max(0.01f, scale), Math.Min(0, limit), 0);

    public static bool Vertical(float x, float y) =>
        Math.Abs(y) >= 24 && Math.Abs(y) >= Math.Abs(x) * 1.2f;
}
