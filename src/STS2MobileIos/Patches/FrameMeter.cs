using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Godot;

namespace STS2MobileIos.Patches;

// Frame callback intervals, not GPU presentation times. Keep a bounded record
// for diagnosing stalls without per-frame disk writes or an overlay.
internal sealed class FrameMeter
{
    private readonly int[] _ms = new int[251];
    private readonly string _path = Path.Combine(OS.GetUserDataDir(), "frame-times.csv");
    private long _last, _start;
    private int _frames, _stalls;
    private double _max;
    private Task _write = Task.CompletedTask;

    public void Tick()
    {
        long now = Stopwatch.GetTimestamp();
        double dt = (now - _last) * 1000d / Stopwatch.Frequency;
        _last = now;
        if (_start == 0 || dt > 5000)
        {
            Reset(now);
            return;
        }
        _frames++;
        _ms[Math.Min((int)Math.Round(dt), 250)]++;
        _max = Math.Max(dt, _max);
        if (dt > 33.34) _stalls++;
        double elapsed = (now - _start) / (double)Stopwatch.Frequency;
        if (elapsed < 20) return;
        if (_write.IsCompleted)
        {
            int cumulative = 0, p95 = 0;
            for (; p95 < 250; p95++)
                if ((cumulative += _ms[p95]) * 100 >= _frames * 95) break;
            var row = FormattableString.Invariant($"{DateTime.UtcNow:O},{_frames/elapsed:F2},{p95},{_max:F1},{_stalls},{Engine.MaxFps}\n");
            _write = Task.Run(() =>
            {
                try
                {
                    if (!File.Exists(_path) || new FileInfo(_path).Length >= 65536)
                        File.WriteAllText(_path, "utc,process_fps,p95_ms_capped250,max_ms,over_33ms,limit\n");
                    File.AppendAllText(_path, row);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            });
        }
        Reset(now);
    }

    private void Reset(long now)
    {
        Array.Clear(_ms);
        _frames = _stalls = 0;
        _max = 0;
        _start = now;
    }
}
