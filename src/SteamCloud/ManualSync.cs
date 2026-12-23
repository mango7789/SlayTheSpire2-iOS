using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public sealed partial class SyncManager
{
    public enum Result { Ready, Uploaded, Identical, Unpaired, ReadOnly, Busy, Error, Conflict, Applied, Auth, Empty, Compared, Changed }
    public static bool Paired => File.Exists(TokenPath);
    public static bool CanUpload => Paired && TwoWay;
    static string QueueDir => Path.Combine(PrivateRoot, "manual-ready");
    public static bool Pending => Directory.Exists(QueueDir);
    public static Result? LastImport { get; private set; }
    static bool PlayFile(string rel) => IsCloudFile(rel) && rel.Length > 8 && rel[7] is >= '1' and <= '3' && rel[8] == '/' && (IsHistory(rel) ||
        Path.GetFileName(rel) is "progress.save" or "current_run.save");
    static string LocalHash(string rel) => File.Exists(LocalPath(rel)) ? Sha1Hex(File.ReadAllBytes(LocalPath(rel))) : "-";

    // Offline recovery for downloads interrupted before the menu could apply them.
    // Every write is atomic and re-applying a partly installed snapshot is idempotent.
    public static Task<bool> BootAsync()
    {
        lock (WriteLock)
        {
            if (_liveWindowClosed) return Task.FromResult(true);
            _liveWindowClosed = true;
        }
        try
        {
            if (Pending) LastImport = Install();
        }
        catch (Exception e)
        {
            Log("[manual] apply: " + e.GetType().Name);
            LastImport = Result.Error;
        }
        return Task.FromResult(true);
    }

    // Called only from the idle main menu, on the game thread. Revalidate the
    // queued snapshot and reload its active profile before returning control.
    public static Result ApplyAtMenu(int activeProfile, Func<string, string, bool> canRead, Action reload)
    {
        if (activeProfile is < 1 or > 3 || canRead == null || reload == null) return Result.Error;
        if (!RunLock.Wait(0)) return Result.Busy;
        try
        {
            if (!Pending) return Result.Identical;
            bool refresh = false;
            var result = Install((rel, json) =>
            {
                refresh |= Number(rel) == activeProfile;
                return canRead(rel, json);
            });
            if (result == Result.Applied && refresh) reload();
            LastImport = result;
            return result;
        }
        catch (Exception e)
        {
            Log("[manual] menu apply: " + e.GetType().Name);
            LastImport = Result.Error;
            return Result.Error;
        }
        finally { RunLock.Release(); }
    }

    static Result Install(Func<string, string, bool> canRead = null)
    {
        var lines = File.ReadAllLines(Path.Combine(QueueDir, "index"));
        var account = ReadToken();
        bool conflict = account == null || lines.Length < 2 || lines[0] != account.Value.steamid.ToString();
        var changes = new List<string>();
        foreach (string line in lines.Skip(1))
        {
            var p = line.Split(' ');
            if (p.Length is not (3 or 4) || !PlayFile(p[0]) ||
                (p.Length == 4 && p[3] is not ("1" or "2" or "3"))) { conflict = true; break; }
            var data = File.ReadAllBytes(Path.Combine(QueueDir, p[0]));
            var current = LocalHash(p[0]);
            if (!IsValidSave(data) || Sha1Hex(data) != p[2] || (current != p[1] && current != p[2]))
            { conflict = true; break; }
            if (canRead != null && !IsHistory(p[0]) && !canRead(p[0], Encoding.UTF8.GetString(data)))
            { conflict = true; break; }
            if (current != p[2]) changes.Add(p[0]);
        }
        // A locally finished run can acquire a history file between download and restart.
        if (!conflict)
        {
            foreach (var rel in changes.Where(IsRunFile))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(QueueDir, rel)));
                var start = Num(doc.RootElement, "start_time");
                if (start > 0 && File.Exists(Path.Combine(Path.GetDirectoryName(LocalPath(rel)), "history", start + ".run")))
                { conflict = true; break; }
            }
        }
        if (conflict)
        {
            Directory.Move(QueueDir, Path.Combine(PrivateRoot, "conflict-" + Guid.NewGuid().ToString("N")));
            return Result.Conflict;
        }
        foreach (string rel in changes.OrderBy(r => IsHistory(r) ? 0 : 1))
            AtomicWrite(LocalPath(rel), File.ReadAllBytes(Path.Combine(QueueDir, rel)));
        Remember(account.Value.steamid, lines.Skip(1).Select(line => line.Split(' '))
            .Select(p => KeyValuePair.Create(p.Length == 4 ? Key(p[0], p[3][0] - '0') : p[0], p[2])));
        // Only the temporary copies are disposable. Keep the original saves in BackupDir.
        var applied = Path.Combine(PrivateRoot, "applied-" + Guid.NewGuid().ToString("N"));
        Directory.Move(QueueDir, applied);
        DiscardStage(applied);
        return Result.Applied;
    }

    static void DiscardStage(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch (IOException) { Log("[manual] temporary files retained"); }
        catch (UnauthorizedAccessException) { Log("[manual] temporary files retained"); }
    }

    public sealed record Summary(int Slots, int Runs, int History, DateTime? Updated);
    public sealed record Changes(int Add, int Replace, int Histories)
    {
        public int Count => Add + Replace;
    }

    public sealed class Comparison
    {
        internal readonly ulong Account;
        internal readonly Dictionary<string,string> LocalFiles, CloudFiles;
        public Summary Phone { get; }
        public Summary Cloud { get; }
        public Changes Download { get; }
        public Changes Upload { get; }
        internal readonly Dictionary<string, string> Anchors;
        internal readonly Dictionary<string, long> LocalTimes, CloudTimes;
        internal readonly bool UploadAllowed;
        internal Pairing Route { get; private set; } = Pairing.Default;
        public Plan Suggested { get; private set; }
        public Comparison Select(Pairing route)
        {
            var copy = (Comparison)MemberwiseClone();
            copy.Route = route ?? throw new ArgumentNullException(nameof(route));
            copy.Suggested = new Plan(copy, CloudTimes);
            return copy;
        }
        public Slot[] PhoneSlots { get; internal set; }
        public Slot[] CloudSlots { get; internal set; }
        internal Comparison(ulong account, Dictionary<string,string> local, Dictionary<string,string> cloud, Dictionary<string,long> times)
        {
            Account = account;
            Anchors = Agreed(account);
            LocalTimes = PhoneTimes();
            CloudTimes = times;
            UploadAllowed = CanUpload;
            LocalFiles = local;
            CloudFiles = cloud;
            Phone = LocalSummary(local.Keys);
            var latest = times.Values.DefaultIfEmpty().Max();
            Cloud = Describe(cloud.Keys, latest > 0 ? DateTimeOffset.FromUnixTimeSeconds(latest).LocalDateTime : null);
            Suggested = new Plan(this, times);
            Download = Diff(cloud, local);
            Upload = Diff(local, cloud);
        }

        static Changes Diff(Dictionary<string,string> source, Dictionary<string,string> dest)
        {
            var changed = source.Keys.Where(r => dest.GetValueOrDefault(r) != source[r]).ToArray();
            int added = changed.Count(r => !dest.ContainsKey(r));
            return new Changes(added, changed.Length - added, changed.Count(IsHistory));
        }

        internal bool Matches(ulong id, Dictionary<string,string> local, Dictionary<string,string> cloud)
            => id == Account && Same(LocalFiles, local) && Same(CloudFiles, cloud);
    }

    static bool Same(Dictionary<string,string> a, Dictionary<string,string> b)
        => a.Count == b.Count && a.All(pair => b.GetValueOrDefault(pair.Key) == pair.Value);

    static IEnumerable<string> LocalNames() => Directory.Exists(SaveRoot)
        ? Directory.EnumerateFiles(SaveRoot, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(SaveRoot, p).Replace(Path.DirectorySeparatorChar, '/')).Where(PlayFile)
        : Enumerable.Empty<string>();

    static Summary Describe(IEnumerable<string> names, DateTime? latest) =>
        new Summary(names.Select(n => n.Split('/')[0]).Distinct().Count(), names.Count(IsRunFile), names.Count(IsHistory), latest);

    static Summary LocalSummary(IEnumerable<string> names) => Describe(names,
        names.Select(n => (DateTime?)File.GetLastWriteTime(LocalPath(n))).Max());

    // The menu requests slot details. Metadata-only callers never fetch save bodies.
    public static async Task<(Result status, Comparison comparison)> CompareAsync(bool details = false)
    {
        if (!RunLock.Wait(0)) return (Result.Busy, null);
        try
        {
            if (Pending) return (Result.Ready, null);
            if (!Paired) return (Result.Unpaired, null);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Comparison preview = null;
            var status = await Task.Run(() => Transfer(false, timeout.Token, null, value => preview = value, details));
            return (status, preview);
        }
        catch (Exception e)
        {
            Log("[manual] compare: " + e.GetType().Name);
            return (Result.Error, null);
        }
        finally { RunLock.Release(); }
    }

    public enum TransferStage { Checking, Downloading, Uploading, Verifying }
    public readonly record struct TransferProgress(TransferStage Stage, int Completed, int Total);

    public static Task<Result> SyncAsync(Comparison comparison, IProgress<TransferProgress> progress = null)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        if (comparison.Suggested.Conflict != Problem.None) return Task.FromResult(Result.Conflict);
        if (comparison.Suggested.LocalOnly > 0 && comparison.Suggested.Downloads == 0)
            return Task.FromResult(Result.ReadOnly);
        return ExecuteAsync(null, comparison, progress);
    }

    public static Task<Result> ManualAsync(bool upload, Comparison expected = null) => ExecuteAsync(upload, expected);

    // A null direction applies the confirmed per-file plan, including mixed directions.
    static async Task<Result> ExecuteAsync(bool? upload, Comparison expected, IProgress<TransferProgress> progress = null)
    {
        if (!RunLock.Wait(0)) return Result.Busy;
        try
        {
            if (Pending) return Result.Ready;
            if (!Paired) return Result.Unpaired;
            if ((upload ?? (expected.Suggested.Uploads > 0)) && !CanUpload) return Result.ReadOnly;
            LastImport = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            return await Task.Run(() => Transfer(upload, timeout.Token, expected, null, progress: progress));
        }
        catch (Exception e)
        {
            Log("[manual] transfer: " + e.GetType().Name);
            return Result.Error;
        }
        finally { RunLock.Release(); }
    }

    static async Task<Result> Transfer(bool? direction, CancellationToken ct, Comparison expected, Action<Comparison> preview, bool details = false, IProgress<TransferProgress> progress = null)
    {
        var auth = ReadToken();
        if (auth == null) return Result.Auth;
        var (acct, token, id) = auth.Value;
        using var cli = new SteamCloudClient(Log);
        int status = await cli.ConnectAndLogonAsync(acct, token, id, ct);
        if (status != 1) return AuthErrors.Contains(status) ? Result.Auth : Result.Error;
        var times = new Dictionary<string,long>();
        async Task<Dictionary<string,string>> ListCloud()
        {
            var all = await cli.EnumerateAsync(APPID, ct);
            if (all.Files.Count != all.TotalFiles) throw new InvalidDataException();
            times = all.Files.Where(f => PlayFile(f.Filename)).ToDictionary(f => f.Filename,
                f => f.Timestamp <= 253402300799UL ? (long)f.Timestamp : 0L);
            return all.Files.Where(f => PlayFile(f.Filename)).ToDictionary(f => f.Filename, f => f.FileSha.ToLowerInvariant());
        }
        var cloud = await ListCloud();
        var local = LocalNames().ToDictionary(r => r, LocalHash);
        if (preview != null)
        {
            if (ReadToken()?.steamid != id) return Result.Changed;
            Remember(id, MatchedFiles(local, cloud), local, cloud);
            var comparison = new Comparison(id, local, cloud, times);
            if (details)
            {
                await ReadDetails(comparison, times, cli, ct);
                comparison = comparison.Select(Pairing.Default);
            }
            preview(comparison);
            return Same(local, cloud) ? Result.Identical : Result.Compared;
        }
        if (expected != null && !expected.Matches(id, local, cloud)) return Result.Changed;
        var plan = direction == null ? expected.Suggested : null;
        var route = plan == null ? Pairing.Default : expected.Route;
        bool MatchesPlan()
        {
            if (plan == null) return true;
            // Both sets of hashes have been rechecked, so the parsed details are still valid.
            var refreshed = new Comparison(id, local, cloud, times)
            {
                PhoneSlots = expected.PhoneSlots, CloudSlots = expected.CloudSlots
            };
            return plan.Matches(refreshed.Select(route).Suggested);
        }
        if (!MatchesPlan()) return Result.Changed;
        var up = plan?.Up ?? (direction == true
            ? local.Keys.Where(r => local[r] != cloud.GetValueOrDefault(r)).ToHashSet() : new HashSet<string>());
        var down = plan?.Down ?? (direction == false
            ? cloud.Keys.Where(r => cloud[r] != local.GetValueOrDefault(r)).ToHashSet() : new HashSet<string>());
        if (up.Count + down.Count == 0)
            return direction != null && (direction.Value ? local : cloud).Count == 0 ? Result.Empty : Result.Identical;
        var files = down.Concat(up).ToList();
        void Report(TransferStage stage, int completed) =>
            progress?.Report(new TransferProgress(stage, completed, files.Count));
        if (files.Any(r => IsHistory(r) && local.ContainsKey(r) && cloud.ContainsKey(route.Remote(r)))) return Result.Conflict;
        var tag = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N");
        var stage = Path.Combine(PrivateRoot, "download-" + tag);
        try
        {
            return await Prepare();
        }
        finally { DiscardStage(stage); }

        async Task<Result> Prepare()
        {
            var index = new List<string> { id.ToString() };
            var ops = new List<CloudOp>();
            var sync = new SyncManager();
            int received = 0;
            if (down.Count > 0) Report(TransferStage.Downloading, 0);
            foreach (var rel in files)
            {
                ct.ThrowIfCancellationRequested();
                bool upload = up.Contains(rel);
                if (upload && ops.Count == 0) Report(TransferStage.Checking, received);
                string remotePath = route.Remote(rel);
                var backup = Path.Combine(BackupDir, (upload ? "cloud-" : "phone-") + tag);
                byte[] device = local.ContainsKey(rel) ? File.ReadAllBytes(LocalPath(rel)) : null;
                byte[] remote = cloud.ContainsKey(remotePath) ? await cli.DownloadAsync(APPID, remotePath, ct) : null;
                if ((device != null && Sha1Hex(device) != local[rel]) ||
                    (cloud.ContainsKey(remotePath) && (remote == null || Sha1Hex(remote) != cloud[remotePath]))) return Result.Conflict;
                byte[] raw = upload ? device : remote, old = upload ? remote : device;
                if (!IsValidSave(raw)) return Result.Error;
                if (IsRunFile(rel))
                {
                    string prefix = rel.Substring(0, rel.LastIndexOf('/') + 1) + "history/";
                    sync._finishedRuns = local.Keys.Concat(cloud.Keys.Select(route.Local)).Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                        .Select(Path.GetFileNameWithoutExtension).ToHashSet();
                    if (sync.RunFinished(raw)) return Result.Conflict;
                }
                if (old != null && (upload || plan != null) && (!IsValidSave(old) ||
                    (Path.GetFileName(rel) == "progress.save" && !ProgressCovers(raw, old, out _)))) return Result.Conflict;
                if (plan != null && old != null && Path.GetFileName(rel) == "progress.save" &&
                    sync.CompareProgress(raw, old) == Winner.Cloud) return Result.Conflict;
                if (plan != null && old != null && IsRunFile(rel))
                {
                    using var from = System.Text.Json.JsonDocument.Parse(raw);
                    using var to = System.Text.Json.JsonDocument.Parse(old);
                    if (Num(from.RootElement, "start_time") != Num(to.RootElement, "start_time") ||
                        Num(from.RootElement, "save_time") < Num(to.RootElement, "save_time") ||
                        Floors(from.RootElement) < Floors(to.RootElement)) return Result.Conflict;
                }
                if (old != null) AtomicWrite(Path.Combine(backup, upload ? remotePath : rel), old);
                if (upload) ops.Add(new CloudOp { Rel = remotePath, Raw = raw, Sha = local[rel] });
                else
                {
                    AtomicWrite(Path.Combine(stage, rel), raw);
                    Report(TransferStage.Downloading, ++received);
                    index.Add(rel + " " + local.GetValueOrDefault(rel, "-") + " " + cloud[remotePath] + " " + Number(remotePath));
                }
            }
            // Re-check both sides after the potentially slow history downloads.
            ct.ThrowIfCancellationRequested();
            Report(TransferStage.Verifying, received);
            var check = await ListCloud();
            if (ReadToken()?.steamid != id || !Same(cloud, check) || !Same(local, LocalNames().ToDictionary(r => r, LocalHash))) return Result.Conflict;
            if (!MatchesPlan()) return Result.Changed;
            if (ops.Count > 0)
            {
                if (!CanUpload) return Result.ReadOnly;
                var stats = new Stats();
                Report(TransferStage.Uploading, received);
                await sync.ExecuteCloudOps(cli, ops, new Dictionary<string,string>(), stats, ct,
                    count => Report(TransferStage.Uploading, received + count));
                if (stats.Pushed != ops.Count) return Result.Error;
                Report(TransferStage.Verifying, received + stats.Pushed);
                var verified = await ListCloud();
                var target = new Dictionary<string,string>(cloud);
                foreach (var op in ops) target[op.Rel] = op.Sha;
                if (!Same(target, verified) || ReadToken()?.steamid != id ||
                    !Same(local, LocalNames().ToDictionary(r => r, LocalHash))) return Result.Changed;
                Remember(id, ops.Select(op => KeyValuePair.Create(route.Anchor(route.Local(op.Rel)), op.Sha)));
            }
            if (down.Count == 0) return Result.Uploaded;
            AtomicWrite(Path.Combine(stage, "index"), Encoding.UTF8.GetBytes(string.Join("\n", index)));
            Directory.Move(stage, QueueDir);
            return Result.Ready;
        }
    }
}
