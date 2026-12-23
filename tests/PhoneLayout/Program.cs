using STS2Mobile.Platform;
using STS2MobileIos.Patches;
int cases = 0;
void Check(bool value)
{
    if (!value) throw new Exception($"Failed case {cases+1}");
    cases++;
}
foreach (var (w,h,left,right) in new[] {
    (2622,1206,186,186), (2622,1206,180,0), (2622,1206,0,0),
    (1920,1080,0,0), (2048,1536,0,0), (2796,1290,0,189), (2436,1125,132,132) })
{
    int initial = FramePolicy.Canvas(w,h,100).height;
    foreach (int scale in new[] {100,110,120,130,140,150,100,150,140})
    {
        var (x,y)=FramePolicy.Canvas(w,h,scale);
        Check(x>=1679 && y>=864);
        Check(Math.Abs((double)x/y*h-w)<=1);
        Check(Math.Abs(initial * 100d/scale - y) <= 1);
        var safe=LandscapeLayoutMath.ComputeSafeBounds(x,y,left*x/(float)w,0,
            x-right*x/(float)w,y-64,w>2*h?0.072:0,ScreenFit.FullScreen,402);
        Check(safe.Left+0.1>=left*x/(float)w && safe.Right-0.1<=x-right*x/(float)w);
        var (cardY, artScale, tickY) = PhoneMetrics.InspectCard(safe, 64);
        Check(artScale > 0 && artScale <= 1 && cardY - 454 * artScale >= safe.Top + 9.99f);
        Check(cardY + 422 * artScale <= tickY - 13.99f && tickY + 64 <= safe.Bottom - 9.99f);
        Check(Math.Abs((cardY - 454 * artScale) - (y - tickY - 64)) < 0.01f);
        Check(PhoneMetrics.TextTip(safe, 301, 270, 360, 108, 220, 268, 300, 330) == (301, 270));
        Check(PhoneMetrics.TextTip(safe, 518, 355, 360, 108, 470, 334, 526, 410) == (534, 355));
        foreach (float tx in new[] { safe.Left, (safe.Left+safe.Right)/2, safe.Right-100 })
        foreach (float ty in new[] { safe.Top, safe.Bottom/2, safe.Bottom-90 })
        {
            var tip = PhoneMetrics.TextTip(safe, tx, ty, 360, 160, tx, ty, tx+100, ty+90);
            Check(tip.x >= safe.Left && tip.x+360 <= safe.Right && tip.y >= safe.Top && tip.y+160 <= safe.Bottom);
            Check(tip.x+360 <= tx || tip.x >= tx+100 || tip.y+160 <= ty || tip.y >= ty+90);
            Check(PhoneMetrics.TextTip(safe, tip.x, tip.y, 360, 160, tx, ty, tx+100, ty+90) == tip);
        }
        Check(PhoneMetrics.TimelineTop(safe)+58<=safe.Bottom-16);
        var (margin, gridWidth) = PhoneMetrics.StatsGrid(safe);
        Check(margin >= safe.Left + 222 && margin + gridWidth + 84 <= safe.Right);
        Check(gridWidth >= 2 * 532 + 24 && gridWidth % 2 == 0);
        Check(Math.Abs((margin + gridWidth/2f) - (safe.Left+safe.Right)/2) <= 0.51f);
        foreach (int rows in new[]{4,5,6})
        {
            float last = y/2f + 294 + PhoneMetrics.MenuShift(safe, rows) + rows * PhoneMetrics.MenuPitch / 2f;
            Check(last <= safe.Bottom - 12);
        }
        float menuShift = PhoneMetrics.MenuShift(safe, 6);
        float top = y/2f + 294 + menuShift - 3*PhoneMetrics.MenuPitch;
        Check(top >= y/2f+40+Math.Max(-100,menuShift));
        float legend = PhoneMetrics.LegendX(safe);
        Check(legend+PhoneMetrics.LegendWidth<=safe.Right-12 && legend>=x/2f);
        Check(y/2f-251>80 && y/2f-251+PhoneMetrics.LegendHeight<safe.Bottom);
        var turn = PhoneMetrics.EndTurn(safe.Width,safe.Bottom);
        Check(turn.x>=0 && turn.x+220<=safe.Width-96);
        Check(turn.y>=0 && turn.y+90<=safe.Bottom-144);
        Check(y/2f + PhoneMetrics.StageShift(y)+215 <= y-310);
        Check(safe.TouchTarget>=Math.Ceiling(y*44/402d));
        Check(x/2-530>=safe.Left && x/2+614<=safe.Right);
        foreach (float row in new[]{187f, y/2f, safe.Bottom-72})
        {
            foreach (var (width,height) in new[]{(342,125),(486,220),(410,520)})
            {
                var tip=PhoneMetrics.SettingsTip(x,187,safe.Bottom,row+32,width,height);
                Check(tip.x>=safe.Left && tip.x+width < x/2f+530-12-320);
                Check(tip.y>=187 && tip.y+height<=safe.Bottom);
                float tickCenter=x/2f+358;
                var tickTip=PhoneMetrics.SettingsTip(x,187,safe.Bottom,row+32,width,height,tickCenter,safe.TouchTarget);
                Check(tickTip.x+width <= tickCenter-safe.TouchTarget/2-24);
                Check(height>150 ? tickTip.x==tip.x : tickTip.x>tip.x);
            }
            foreach (float content in new[]{64f,220f,320f,384f,600f,1024f,1920f})
            {
                float end = row+64;
                var (up,room)=PhoneMetrics.Popup(8,safe.Bottom-8,row,end,Math.Min(600,content));
                Check(room>0 && (up ? row-room>=7.9f : end+room<=safe.Bottom-7.9f));
                float limit=Math.Min(0,room-content);
                Check(PhoneMetrics.Drag(0,-5000,1,limit)==limit);
                Check(PhoneMetrics.Drag(limit,5000,1,limit)==0);
                if(content<=320) Check(limit==0);
            }
        }
    }
}
Check(FramePolicy.MinZoom==100 && FramePolicy.MaxZoom==150 && FramePolicy.Step==10);
Check(FramePolicy.DefaultZoom==130 && FramePolicy.ImportZoom(120,true)==130);
Check(FramePolicy.DisplayPercent(FramePolicy.DefaultZoom)==100);
Check(FramePolicy.DisplayPercent(FramePolicy.ImportZoom(120,true))==100);
Check(FramePolicy.Canvas(2622,1206,FramePolicy.DefaultZoom)==(2168,997));
Check(Enumerable.Range(0,6).Select(i=>FramePolicy.DisplayPercent(100+10*i))
    .SequenceEqual(new[]{77,85,92,100,108,115}));
for (int chosen=100; chosen<=150; chosen+=10)
    Check(FramePolicy.ImportZoom(chosen,false)==chosen);
Check(FramePolicy.Zoom(115)==120 && FramePolicy.Zoom(105)==110);
Check(FramePolicy.Zoom(-1)==100 && FramePolicy.Zoom(180)==150);
Check(FramePolicy.Canvas(2622,1206,150)==(1878,864));
Check(FramePolicy.Canvas(0,0,100)==(1920,1080));
Check(FramePolicy.Canvas(2622,1206,120)==(2348,1080));
Check(PhoneMetrics.Popup(0,1000,800,864,320)==(true,320f));
Check(PhoneMetrics.Popup(0,1000,100,164,320)==(false,320f));
Check(PhoneMetrics.Vertical(1,24));
Check(!PhoneMetrics.Vertical(40,30));
Check(!PhoneMetrics.Vertical(0,23));
Check(FramePolicy.Cap(120,0)==60);
Check(FramePolicy.Cap(0,0)==60);
Check(FramePolicy.Cap(120,2)==40);
Check(FramePolicy.Cap(60,3)==30);
Check(FramePolicy.Cap(24,1)==24);
Console.WriteLine($"{cases} checks passed");
