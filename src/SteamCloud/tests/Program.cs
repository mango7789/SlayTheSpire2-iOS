// Scenario tests for SyncManager's three-way reconcile. Each case builds a device-vs-cloud situation, runs
// one real sync phase, and checks both sides. Exit code = number of failed checks.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Result = SyncManager.Result;

static class Program
{
    static int _fail, _pass;
    static readonly List<string> Logs = new();
    const string PROG = "profile1/saves/progress.save", RUN = "profile1/saves/current_run.save",
                 PREFS = "profile1/saves/prefs.save", PROF = "profile.save", HIST = "profile1/saves/history/1790000000.run";

    static string Progress(int floors, int wins, params string[] cards) =>
        $"{{\"floors_climbed\":{floors},\"character_stats\":[{{\"wins\":{wins},\"losses\":0}}],\"discovered_cards\":[{string.Join(",", cards.Select(c => "\"" + c + "\""))}],\"total_playtime\":{floors * 10}}}";
    static string Run(long start, long save) => $"{{\"start_time\":{start},\"save_time\":{save},\"map_point_history\":[[{{}},{{}}]]}}";
    static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    static string Root => Path.Combine(ProjectSettings.UserDir, "default", "1");
    static string LocalFile(string rel) => Path.Combine(Root, rel);
    static string Local(string rel) => File.Exists(LocalFile(rel)) ? File.ReadAllText(LocalFile(rel)) : null;
    static void SetLocal(string rel, string content) { Directory.CreateDirectory(Path.GetDirectoryName(LocalFile(rel))); if (content == null) File.Delete(LocalFile(rel)); else File.WriteAllText(LocalFile(rel), content); }
    static string Cloud(string rel) => SteamCloudClient.Cloud.TryGetValue(rel, out var b) ? Encoding.UTF8.GetString(b) : null;
    static void SetCloud(string rel, string content) { if (content == null) SteamCloudClient.Cloud.Remove(rel); else SteamCloudClient.Cloud[rel] = B(content); }

    static readonly Type SM = typeof(SyncManager);
    static void SetStatic(string f, object v) => SM.GetField(f, BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, v);

    static void Reset()
    {
        ProjectSettings.UserDir = Path.Combine(Path.GetTempPath(), "synctests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ProjectSettings.UserDir);
        File.WriteAllText(Path.Combine(ProjectSettings.UserDir,"two-way"), "1");
        SteamCloudClient.Connections = 0; SteamCloudClient.Gate = null; SteamCloudClient.Offline = false;
        SteamCloudClient.Times.Clear(); SteamCloudClient.Cloud.Clear(); SteamCloudClient.Calls.Clear(); SteamCloudClient.LogonResult = 1; Logs.Clear();
        SteamCloudClient.Busy = false; SteamCloudClient.OpenBatches = 0; SteamCloudClient.BatchesBegun = 0;
        string payload = Convert.ToBase64String(B("{\"sub\":\"76561190000000001\",\"exp\":4102444800}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        File.WriteAllText(Path.Combine(ProjectSettings.UserDir, "steam_token.json"), $"{{\"AccountName\":\"test\",\"RefreshToken\":\"x.{payload}.y\"}}");
        SetStatic("_liveWindowClosed", false);
    }

    static bool Run(string phase)
    {
        var ph = Enum.Parse(SM.GetNestedType("Phase", BindingFlags.NonPublic), phase);
        var m = SM.GetMethod("RunAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        return ((Task<bool>)m.Invoke(new SyncManager(), new[] { ph, (object)CancellationToken.None })).GetAwaiter().GetResult();
    }
    static int RunAndCountBatches() { int b = SteamCloudClient.BatchesBegun; Run("Push"); return SteamCloudClient.BatchesBegun - b; }
    static void Boot() { Run("BootLive"); SetStatic("_liveWindowClosed", true); }

    static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _pass++; else { _fail++; Console.WriteLine($"  FAIL {name} {detail}"); foreach (var l in Logs.TakeLast(6)) Console.WriteLine("     | " + l); }
    }
    static bool BackupExists(string rel, string kind) =>
        Directory.Exists(Path.Combine(ProjectSettings.UserDir, "save-backups", rel.Replace('/', '_'))) &&
        Directory.GetFiles(Path.Combine(ProjectSettings.UserDir, "save-backups", rel.Replace('/', '_')), $"*.{kind}.bak").Any();

    // both sides agree on everything -> manifest records the common base
    static void Baseline(params (string rel, string content)[] files)
    {
        foreach (var (rel, c) in files) { SetLocal(rel, c); SetCloud(rel, c); }
        Run("BootLive"); Run("BootHistory"); SetStatic("_liveWindowClosed", false); SteamCloudClient.Calls.Clear();
    }

    static void Case(string name, Action body) { Console.WriteLine(name); Reset(); try { body(); } catch (Exception e) { _fail++; Console.WriteLine($"  FAIL threw {e.InnerException ?? e}"); } }

    sealed class TransferLog : List<SyncManager.TransferProgress>, IProgress<SyncManager.TransferProgress>
    {
        public void Report(SyncManager.TransferProgress update) => Add(update);
    }

    static int Main()
    {
        GD.Sink = s => Logs.Add(s);

        Result Manual(bool up = false) => SyncManager.ManualAsync(up).GetAwaiter().GetResult();
        bool Snapshot(string side, string rel, string value) =>
            Directory.GetDirectories(Path.Combine(ProjectSettings.UserDir, "save-backups"), side + "-*")
                .Any(d => File.Exists(Path.Combine(d, rel)) && File.ReadAllText(Path.Combine(d, rel)) == value);

        SyncManager.Comparison Compare() => SyncManager.CompareAsync().GetAwaiter().GetResult().comparison;
        Result Apply(SyncManager.Comparison c) => SyncManager.SyncAsync(c).GetAwaiter().GetResult();
        void Stamp(string rel, long local, ulong cloud)
        {
            File.SetLastWriteTimeUtc(LocalFile(rel), DateTimeOffset.FromUnixTimeSeconds(local).UtcDateTime);
            SteamCloudClient.Times[rel] = cloud;
        }
        Case("First comparison uses each file time, not the latest history", () =>
        {
            SetLocal(PROG, Progress(100, 3)); SetCloud(PROG, Progress(120, 4));
            SetLocal(HIST, "{}"); Stamp(PROG, 1000, 2000);
            var c = Compare();
            Check("mixed preview", c.Suggested.UsedTime && c.Suggested.Downloads == 1 && c.Suggested.Uploads == 1 &&
                c.Suggested.Replacements == 1 && c.Suggested.Conflict == SyncManager.Problem.None);
            Check("no writes during preview", SteamCloudClient.Calls.Count == 0 && !SyncManager.Pending);
            Check("mixed result", Apply(c) == Result.Ready && Cloud(HIST) == "{}" && Local(PROG) == Progress(100, 3));
            SyncManager.BootAsync().Wait();
            Check("converged", Local(PROG) == Cloud(PROG) && Compare().Suggested.Uploads == 0);
        });
        Case("Equal content ignores dates and establishes a shared base", () =>
        {
            SetLocal(PROG, Progress(5, 1)); SetCloud(PROG, Local(PROG)); Stamp(PROG, 900, 1200);
            Check("equal", Apply(Compare()) == Result.Identical && SteamCloudClient.Calls.Count == 0);
            SetCloud(PROG, Progress(9, 2)); Stamp(PROG, 1200, 900);
            var c = Compare();
            Check("cloud alone changed", c.Suggested.Downloads == 1 && !c.Suggested.UsedTime);
            Check("queued", Apply(c) == Result.Ready);
            SyncManager.BootAsync().Wait();
            SetLocal(PROG, Progress(11, 2)); Stamp(PROG, 900, 1300);
            c = Compare();
            Check("installed base", c.Suggested.Uploads == 1 && !c.Suggested.UsedTime && Apply(c) == Result.Uploaded);
            SetCloud(PROG, Progress(12, 3)); Stamp(PROG, 2000, 1000);
            Check("verified upload advances base", Compare().Suggested.Downloads == 1);
        });
        Case("Both changed, timestamps cannot override divergence", () =>
        {
            SetLocal(PROG, Progress(5, 1)); SetCloud(PROG, Local(PROG)); Compare();
            SetLocal(PROG, Progress(6, 1)); SetCloud(PROG, Progress(7, 2)); Stamp(PROG, 800, 1500);
            var c = Compare();
            Check("conflict", c.Suggested.Conflict == SyncManager.Problem.BothChanged && c.Suggested.ConflictProfile == "1");
            Check("no write", Apply(c) == Result.Conflict && SteamCloudClient.Calls.Count == 0 && !SyncManager.Pending);
        });
        Case("Equal or unreliable times do not decide", () =>
        {
            SetLocal(PROG, Progress(5, 1)); SetCloud(PROG, Progress(7, 1));
            foreach (var time in new ulong[]{ 0, 999, 1000, 1001, 253402300799UL, ulong.MaxValue })
            {
                Stamp(PROG, 1000, time);
                Check("ambiguous "+time, Compare().Suggested.Conflict == SyncManager.Problem.UncertainTime);
            }
            Stamp(PROG, 1000, 2000);
            var plan = Compare();
            Stamp(PROG, 3000, 2000);
            Check("direction changed after preview", Apply(plan) == Result.Changed && SteamCloudClient.Calls.Count == 0);
        });
        Case("Immutable history conflict and vanished active run", () =>
        {
            SetLocal(HIST, "{}"); SetCloud(HIST, "{\"changed\":1}");
            Check("history", Compare().Suggested.Conflict == SyncManager.Problem.DifferentHistory);
            SetCloud(HIST, "{}"); SetLocal(RUN, Run(800, 900)); SetCloud(RUN, Local(RUN)); Compare();
            SetLocal(RUN, null);
            Check("no resurrection", Compare().Suggested.Conflict == SyncManager.Problem.MissingSave);
            SetCloud(RUN, null); Compare(); SetCloud(RUN, Run(1200, 1400));
            Check("new run after both closed", Compare().Suggested.Downloads == 1);
        });
        Case("Prevent mixing run and progress within one profile", () =>
        {
            SetLocal(PROG, Progress(5, 1)); SetCloud(RUN, Run(123, 456));
            Check("split", Compare().Suggested.Conflict == SyncManager.Problem.SplitProgress);
            SetCloud(RUN, null); SetCloud("profile2/saves/progress.save", Progress(10, 2));
            var c = Compare();
            Check("separate profiles", c.Suggested.Uploads == 1 && c.Suggested.Downloads == 1 && Apply(c) == Result.Ready);
        });
        Case("Guards before a single cloud write", () =>
        {
            SetLocal(HIST, "{}"); SetCloud(PROG, Progress(21, 2)); SetLocal(PROG, Progress(20, 2, "A"));
            Stamp(PROG, 1000, 2000);
            Check("missing unlock", Apply(Compare()) == Result.Conflict && SteamCloudClient.BatchesBegun == 0 && !SyncManager.Pending);
            SetLocal(PROG, Progress(20, 2)); Stamp(PROG, 1000, 2000);
            SteamCloudClient.Busy = true;
            Check("busy leaves no queue", Apply(Compare()) == Result.Error && !SyncManager.Pending);
            var approved = Compare();
            File.WriteAllText(Path.Combine(ProjectSettings.UserDir,"two-way"), "0");
            Check("permission changed", Apply(approved) == Result.ReadOnly && SteamCloudClient.BatchesBegun == 0);
            var readOnly = Compare();
            Check("only safe downloads", readOnly.Suggested.LocalOnly == 1 && readOnly.Suggested.Uploads == 0 &&
                readOnly.Suggested.Downloads == 1 && Apply(readOnly) == Result.Ready && SteamCloudClient.BatchesBegun == 0);
            SyncManager.BootAsync().Wait();
            Check("retained local only", Local(HIST) != null && Cloud(HIST) == null && Local(PROG) == Cloud(PROG));
            Check("no writable changes", Apply(Compare()) == Result.ReadOnly);
        });
        Case("No rollback or unrelated current run replacement by timestamp", () =>
        {
            SetLocal(RUN, Run(100, 800)); SetCloud(RUN, Run(100, 700)); Stamp(RUN, 900, 1200);
            Check("older checkpoint", Apply(Compare()) == Result.Conflict && !SyncManager.Pending);
            SetCloud(RUN, Run(300, 900));
            Check("different runs", Apply(Compare()) == Result.Conflict && !SyncManager.Pending);
        });

        Case("Rollback from a newer timestamp is blocked", () =>
        {
            SetLocal(PROG, Progress(30, 1)); SetCloud(PROG, Progress(12, 1)); Stamp(PROG, 800, 900);
            Check("less progress", Apply(Compare()) == Result.Conflict && !SyncManager.Pending);
        });
        Case("A run finished between download and launch stays finished", () =>
        {
            SetCloud(RUN, Run(1790000000, 1790000100));
            Check("staged", Apply(Compare()) == Result.Ready);
            SetLocal(HIST, "{}");
            SyncManager.BootAsync().Wait();
            Check("not resurrected", SyncManager.LastImport == Result.Conflict && Local(RUN) == null);
        });
        Case("Six fixed slots compare by number, independent of enumeration order", () =>
        {
            SetLocal("profile2/saves/progress.save", Progress(31, 1));
            SetLocal(PROG, Progress(12, 1)); SetCloud(PROG, Progress(22, 2));
            SetCloud(RUN, Run(321, 500)); SetCloud(HIST, "{}");
            Stamp(PROG, 1000, 2000);
            SteamCloudClient.Times[RUN] = 3000;
            SetCloud("profile4/saves/progress.save", Progress(90, 9));
            var c = SyncManager.CompareAsync(details: true).Result.comparison;
            Check("fixed sizes", c.PhoneSlots.Length == 3 && c.CloudSlots.Length == 3);
            Check("playtime", c.PhoneSlots[0].Seconds == 120 && c.CloudSlots[0].Seconds == 220);
            Check("current run", c.CloudSlots[0].Floor == 2 && c.PhoneSlots[0].Floor == null && c.CloudSlots[0].History == 1);
            Check("timestamps", c.CloudSlots[0].Updated == DateTimeOffset.FromUnixTimeSeconds(3000).LocalDateTime &&
                c.PhoneSlots[0].Updated == DateTimeOffset.FromUnixTimeSeconds(1000).LocalDateTime);
            Check("slot 2", c.PhoneSlots[1].Number == 2 && c.PhoneSlots[1].Seconds == 310 && !c.CloudSlots[1].Exists);
            Check("slot 3", !c.PhoneSlots[2].Exists && !c.CloudSlots[2].Exists);
            Check("directions", c.Suggested.ForSlot(1) == SyncManager.Plan.State.Download &&
                c.Suggested.ForSlot(2) == SyncManager.Plan.State.Upload && c.Suggested.ForSlot(3) == SyncManager.Plan.State.Equal);
            Check("no transfers outside visible slots", c.Suggested.Downloads == 3 && c.Suggested.Uploads == 1);
            Check("no history fetch, no writes", SteamCloudClient.Calls.Count == 2 &&
                SteamCloudClient.Calls.All(x => x == "down " + PROG || x == "down " + RUN) &&
                !SyncManager.Pending && SteamCloudClient.BatchesBegun == 0 && Local(PROG) == Progress(12, 1));
        });
        Case("Matching file content reused, empty cards remain distinct from missing metadata", () =>
        {
            SetLocal(PROG, Progress(60, 5)); SetCloud(PROG, Local(PROG));
            SetCloud("profile3/saves/history/123.run","{}");
            var c = SyncManager.CompareAsync(true).Result.comparison;
            Check("no bodies needed", SteamCloudClient.Calls.Count == 0);
            Check("third slot", c.CloudSlots[2].History == 1 && c.CloudSlots[2].Exists &&
                c.CloudSlots[2].Seconds == null && c.CloudSlots[0].Seconds == 600);
            Check("offline local entries", SyncManager.PhoneSlotsAsync().Result[0].Seconds == 600);
        });

        var p2 = PROG.Replace("profile1", "profile2");
        var p3 = PROG.Replace("profile1", "profile3");
        var h3 = HIST.Replace("profile1", "profile3");
        var r3 = RUN.Replace("profile1", "profile3");
        SyncManager.Pairing Cross(int mask) => new(new[] { 3, 2, 1 }, mask);
        Case("Drag changes the pairing, never writes or implicitly selects", () =>
        {
            SetLocal(PROG, Progress(5, 1)); SetCloud(p3, Progress(5, 1));
            var pairs = SyncManager.Pairing.Default.Swap(1, 3);
            Check("only unaffected row selected", pairs.Selected == 2 && pairs.CloudSlot(1) == 3 && pairs.CloudSlot(3) == 1);
            Check("swap back", pairs.Swap(3,1).CloudSlot(1) == 1 && pairs.Toggle(2).Selected == 0);
            bool rejected = false;
            try { new SyncManager.Pairing(new[] { 3, 3, 1 }, 1); } catch (ArgumentException) { rejected = true; }
            Check("duplicate target rejected", rejected);
            var initial = Compare();
            Check("zero selected", Apply(initial.Select(Cross(0))) == Result.Identical && !SyncManager.Pending);
            var identical = initial.Select(Cross(1)).Suggested;
            Check("matched slots identical", identical.ForSlot(1) == SyncManager.Plan.State.Equal && identical.Uploads + identical.Downloads == 0);
            Check("original comparison unchanged", initial.Suggested.Uploads == 1 && initial.Suggested.Downloads == 1 && SteamCloudClient.BatchesBegun == 0);
        });
        Case("Equal saves in different slots provide a separate baseline", () =>
        {
            SetLocal(PROG, Progress(10, 1)); SetCloud(p3, Local(PROG));
            Compare();
            SetCloud(p3, Progress(11, 1)); SteamCloudClient.Times[p3] = 2000;
            var preview = Compare();
            Check("same-slot view unchanged", preview.Suggested.Uploads == 1 && preview.Suggested.Downloads == 1);
            Check("cross-slot ignores reversed clock", preview.Select(Cross(1)).Suggested.Downloads == 1);
        });
        Case("Single download from Steam 3 to phone 1 with history and active run", () =>
        {
            SetCloud(p3, Progress(30, 1)); SetCloud(r3, Run(300, 400)); SetCloud(h3, "{}");
            SetCloud(PROG, Progress(75, 2)); SetLocal(p2, Progress(4, 0));
            var preview = Compare().Select(Cross(1));
            Check("only three files", preview.Suggested.Downloads == 3 && preview.Suggested.Uploads == 0);
            Check("stage only", Apply(preview) == Result.Ready && Local(PROG) == null && Cloud(p2) == null);
            SyncManager.BootAsync().Wait();
            Check("installed mapped slot", Local(PROG) == Cloud(p3) && Local(RUN) == Cloud(r3) && Local(HIST) == Cloud(h3));
            Check("unselected unchanged", Local(p3) == null && Local(p2) == Progress(4, 0) && Cloud(PROG) == Progress(75, 2));
            SetCloud(p3, Progress(31, 1)); SteamCloudClient.Times[p3] = 1000;
            Check("mapped common base outranks time", Compare().Select(Cross(1)).Suggested.Downloads == 1);
        });
        Case("Mixed cross-slot transfer excludes a conflicting middle slot", () =>
        {
            SetLocal(PROG, Progress(12, 1)); SetLocal(HIST, "{}"); SetCloud(PROG, Progress(18, 2));
            SetLocal(p2, Progress(8, 1)); SetCloud(p2, Progress(6, 1)); Stamp(p2, 900, 900);
            var preview = Compare();
            Check("blocked when all selected", preview.Select(Cross(7)).Suggested.ForSlot(2) == SyncManager.Plan.State.Conflict);
            var selected = preview.Select(Cross(5));
            Check("selected upload and download", selected.Suggested.Uploads == 2 && selected.Suggested.Downloads == 1);
            Check("apply selection", Apply(selected) == Result.Ready && Cloud(p3) == Local(PROG) && Cloud(h3) == Local(HIST));
            SyncManager.BootAsync().Wait();
            Check("no cross-contamination", Local(p3) == Cloud(PROG) && Local(h3) == null && Cloud(HIST) == null);
            Check("conflict untouched", Local(p2) == Progress(8, 1) && Cloud(p2) == Progress(6, 1));
            SetLocal(PROG, Progress(14, 1)); Stamp(PROG, 100, 2000); SteamCloudClient.Times[p3] = 2000;
            Check("upload verified base uses correct destination", Compare().Select(Cross(1)).Suggested.Uploads == 1);
        });
        Case("Mapped backup and stale selection protection", () =>
        {
            SetLocal(PROG, Progress(10, 1)); SetCloud(p3, Progress(8, 1)); Stamp(PROG, 3000, 5000);
            SteamCloudClient.Times[p3] = 1000;
            var preview = Compare().Select(Cross(1));
            SetCloud(p3, Progress(9, 1));
            Check("stale selection refused", Apply(preview) == Result.Changed && SteamCloudClient.BatchesBegun == 0);
            Check("upload Steam 3 only", Apply(Compare().Select(Cross(1))) == Result.Uploaded && Cloud(PROG) == null && Cloud(p3) == Local(PROG));
            Check("backup original Steam 3", Snapshot("cloud", p3, Progress(9, 1)));
        });
        Case("Download applies in the open menu without booting a second time", () =>
        {
            SyncManager.BootAsync().Wait();
            SetCloud(p3, Progress(18, 2)); SetCloud(r3, Run(400, 410));
            int refreshed = 0, validated = 0;
            Check("menu stage", Apply(Compare().Select(Cross(1))) == Result.Ready);
            var status = SyncManager.ApplyAtMenu(1, (path, json) =>
            {
                validated++;
                return path == PROG && json == Cloud(p3) || path == RUN && json == Cloud(r3);
            }, () =>
            {
                refreshed++;
                Check("refresh sees new files", Local(PROG) == Cloud(p3) && Local(RUN) == Cloud(r3));
            });
            Check("one live refresh", status == Result.Applied && refreshed == 1 && validated == 2 && !SyncManager.Pending);
            Check("idempotent", SyncManager.ApplyAtMenu(1, (_,_) => true, () => refreshed++) == Result.Identical && refreshed == 1);
        });
        Case("Other slot import does not change the active profile", () =>
        {
            SyncManager.BootAsync().Wait();
            SetLocal(PROG, Progress(42, 1)); SetCloud(PROG, Progress(15, 1));
            int refreshed = 0;
            Check("other slot stage", Apply(Compare().Select(Cross(4))) == Result.Ready);
            Check("other slot loaded", SyncManager.ApplyAtMenu(1, (_,_) => true, () => refreshed++) == Result.Applied &&
                Local(p3) == Cloud(PROG) && Local(PROG) == Progress(42, 1) && refreshed == 0 && !SyncManager.Pending);
        });
        Case("Menu rejects unreadable data or concurrent progress changes before writes", () =>
        {
            SyncManager.BootAsync().Wait();
            SetCloud(PROG, Progress(7, 1)); SetCloud(p2, Progress(8, 1));
            int refreshed = 0;
            Check("stage two slots", Apply(Compare()) == Result.Ready);
            Check("bad second file rejects both", SyncManager.ApplyAtMenu(1,(path,_) => path != p2, () => refreshed++) == Result.Conflict &&
                Local(PROG) == null && Local(p2) == null && refreshed == 0 && !SyncManager.Pending);
            Check("stage again", Apply(Compare()) == Result.Ready);
            SetLocal(PROG, Progress(9, 2));
            Check("late change retained", SyncManager.ApplyAtMenu(1,(_,_) => true, () => refreshed++) == Result.Conflict &&
                Local(PROG) == Progress(9, 2) && Local(p2) == null && refreshed == 0 && !SyncManager.Pending);
        });
        Case("Progress counts selected files only, after staging or successful upload", () =>
        {
            SetLocal(PROG, Progress(5, 1)); SetLocal(HIST, "{}"); SetCloud(PROG, Progress(20, 1));
            SetLocal(p2, Progress(12, 2));
            var updates = new TransferLog();
            var status = SyncManager.SyncAsync(Compare().Select(Cross(5)), updates).GetAwaiter().GetResult();
            Check("mixed results", status == Result.Ready && Cloud(p2) == null);
            Check("only three selected", updates.Count > 0 && updates.All(p => p.Total == 3));
            Check("monotone completed count", updates.Select(p => p.Completed).Distinct().SequenceEqual(new[] { 0, 1, 2, 3 }) &&
                updates.Select(p => p.Completed).SequenceEqual(updates.Select(p => p.Completed).Order()));
            Check("received before uploading", updates.Any(p => p.Stage == SyncManager.TransferStage.Downloading && p.Completed == 1)
                && updates.Any(p => p.Stage == SyncManager.TransferStage.Uploading && p.Completed == 2));
            Check("verification last", updates.Last() == new SyncManager.TransferProgress(SyncManager.TransferStage.Verifying, 3, 3));
        });
        Case("Failed uploads never advance the count", () =>
        {
            SetLocal(PROG, Progress(3, 1)); SteamCloudClient.Busy = true;
            var updates = new TransferLog();
            Check("no false success", SyncManager.SyncAsync(Compare(), updates).Result == Result.Error &&
                updates.Count > 0 && updates.All(p => p.Completed == 0));
        });
        Case("New phone profile must not win over an older played Steam save", () =>
        {
            SetLocal(PROG, Progress(0, 0)); SetCloud(p3, Progress(19, 1));
            SetCloud(r3, Run(300, 500)); SteamCloudClient.Times[p3] = 1000;
            var preview = SyncManager.CompareAsync(details: true).Result.comparison.Select(Cross(1));
            Check("blank file timestamp ignored", preview.Suggested.Downloads == 2 && preview.Suggested.Uploads == 0 &&
                preview.Suggested.Conflict == SyncManager.Problem.None);
            Check("confirmation rechecks same plan", Apply(preview) == Result.Ready && SteamCloudClient.BatchesBegun == 0);
        });
        Case("Paired boot is offline, no implicit sync", () =>
        {
            SetCloud(PROG, Progress(30, 2));
            SetStatic("_liveWindowClosed", false); SyncManager.BootAsync().Wait();
            Check("no connection", SteamCloudClient.Connections == 0 && Local(PROG) == null);
        });
        Case("Check permissions before login", () =>
        {
            File.WriteAllText(Path.Combine(ProjectSettings.UserDir, "two-way"), "0");
            Check("read-only", Manual(true) == Result.ReadOnly);
            File.Delete(Path.Combine(ProjectSettings.UserDir, "steam_token.json"));
            Check("unpaired", Manual() == Result.Unpaired && SteamCloudClient.Connections == 0);
        });
        Case("Manual download is staged, backed up and never uploads", () =>
        {
            var before = Progress(10, 1);
            SetLocal(PROG, before); SetCloud(PROG, Progress(20, 2));
            SetCloud(PREFS, "{}"); SetCloud(HIST, Run(1790000000, 30)); SetLocal(RUN, Run(900, 2));
            SetCloud("profile1/saves/../progress.save", "{}");
            Check("only staged", Manual() == Result.Ready && Local(PROG) == before && Local(HIST) == null);
            Check("backup", Snapshot("phone", PROG, before));
            Check("cannot upload until restart", Manual(true) == Result.Ready && SteamCloudClient.Connections == 1);
            SetStatic("_liveWindowClosed", false); SyncManager.BootAsync().Wait();
            Check("only progress and history loaded", Local(PROG) == Cloud(PROG) && Local(HIST) == Cloud(HIST) && Local(PREFS) == null);
            Check("no deletes or uploads", Local(RUN) != null && SteamCloudClient.BatchesBegun == 0 && SteamCloudClient.Connections == 1);
            Check("never applied twice", !SyncManager.Pending && Manual() == Result.Identical);
        });
        Case("Phone edits after download stop the entire import", () =>
        {
            SetCloud(PROG, Progress(30, 2)); SetCloud(RUN, Run(900, 2));
            Check("ready", Manual() == Result.Ready);
            SetLocal(PROG, Progress(80, 5)); SyncManager.BootAsync().Wait();
            Check("all untouched", SyncManager.LastImport == Result.Conflict && Local(PROG) == Progress(80, 5) && Local(RUN) == null);
        });
        Case("Cloud changes are backed up before upload, extra files remain", () =>
        {
            var before = Progress(10, 1);
            SetCloud(PROG, before); SetLocal(PROG, Progress(30, 3));
            SetCloud(HIST, "{}"); SetLocal(RUN, Run(900, 2)); SetLocal(PREFS, "{}");
            Check("verified", Manual(true) == Result.Uploaded && Cloud(PROG) == Local(PROG) && Cloud(RUN) == Local(RUN));
            Check("backup", Snapshot("cloud", PROG, before));
            Check("one-way", Cloud(HIST) != null && Local(HIST) == null && Cloud(PREFS) == null && SteamCloudClient.OpenBatches == 0);
        });
        Case("No batch starts when progress would lose unlocks", () =>
        {
            SetCloud(PROG, Progress(10, 1, "B")); SetLocal(PROG, Progress(80, 8)); SetLocal(RUN, Run(900, 1));
            Check("blocked", Manual(true) == Result.Conflict && SteamCloudClient.BatchesBegun == 0);
        });
        Case("Concurrent attempts, network and auth errors", () =>
        {
            SteamCloudClient.Gate = new TaskCompletionSource<int>();
            var pending = SyncManager.ManualAsync(false);
            Check("locked", Manual() == Result.Busy);
            SteamCloudClient.Gate.SetResult(5);
            Check("auth rejected", pending.Result == Result.Auth);
            SteamCloudClient.Offline = true;
            Check("offline", Manual() == Result.Error && !SyncManager.Pending);
        });
        Case("Invalid remote bytes cannot be installed", () =>
        {
            SetCloud(PROG, "invalid");
            Check("failed", Manual() == Result.Error && !SyncManager.Pending && Local(PROG) == null);
        });
        Case("Finished runs and diverged histories cannot be overwritten", () =>
        {
            SetCloud(RUN, Run(1790000000, 4)); SetLocal(HIST, "{}");
            Check("finished", Manual() == Result.Conflict);
            SetCloud(HIST, Run(1790000000, 4));
            Check("history protection", Manual(true) == Result.Conflict && SteamCloudClient.BatchesBegun == 0);
        });
        Case("Steam busy is not reported as success", () =>
        {
            SetLocal(PROG, Progress(5, 1)); SteamCloudClient.Busy = true;
            Check("failed", Manual(true) == Result.Error && Cloud(PROG) == null);
        });

        Case("A second platform init cannot install a download in a live game", () =>
        {
            SyncManager.BootAsync().Wait();
            SetCloud(PROG, Progress(42, 3));
            Check("staged", Manual() == Result.Ready);
            SyncManager.BootAsync().Wait();
            Check("waits for cold launch", SyncManager.Pending && Local(PROG) == null);
        });
        Case("Changed pairing blocks pending download", () =>
        {
            SetCloud(PROG, Progress(42, 3));
            Check("staged", Manual() == Result.Ready);
            File.Delete(Path.Combine(ProjectSettings.UserDir, "steam_token.json"));
            SyncManager.BootAsync().Wait();
            Check("no account crossover", SyncManager.LastImport == Result.Conflict && !SyncManager.Pending && Local(PROG) == null);
        });
        Case("A corrupt staged file leaves the entire phone snapshot intact", () =>
        {
            SetCloud(PROG, Progress(42, 3)); SetCloud(RUN, Run(120, 150));
            Check("staged", Manual() == Result.Ready);
            File.WriteAllText(Path.Combine(ProjectSettings.UserDir, "manual-ready", RUN), Run(120, 180));
            SyncManager.BootAsync().Wait();
            Check("all hashes checked before import", SyncManager.LastImport == Result.Conflict && Local(PROG) == null && Local(RUN) == null);
        });
        Case("Manual pairing ignores graphic preferences, invalid paths and multiplayer saves", () =>
        {
            SetCloud(PREFS, "{}"); SetCloud("profile1/saves/current_run_mp.save", "{}");
            SetCloud("profile7/saves/../progress.save", "{}"); SetCloud(PROF, "{}");
            Check("nothing to import", Manual() == Result.Empty && !SyncManager.Pending);
            Check("no content fetched", SteamCloudClient.Calls.Count == 0);
        });

        Case("Compare reads metadata only and guards the exact confirmed state", () =>
        {
            SetCloud(PROG, Progress(5, 1)); SetCloud(HIST, "{}");
            SetLocal(PROG, Progress(7, 1)); SetLocal(RUN, Run(123, 500));
            var result = SyncManager.CompareAsync().Result;
            var plan = result.comparison;
            Check("metadata only", result.status == Result.Compared && SteamCloudClient.Calls.Count == 0);
            Check("summary", plan.Phone.Slots == 1 && plan.Cloud.History == 1 && plan.Phone.Runs == 1);
            Check("changes", plan.Download.Add == 1 && plan.Upload.Replace == 1 && plan.Download.Histories == 1);
            SetCloud(PROG, Progress(15, 2));
            Check("changed cloud blocks upload", SyncManager.ManualAsync(true, plan).Result == Result.Changed);
            var latest = SyncManager.CompareAsync().Result.comparison;
            SetLocal(PROG, Progress(21, 3));
            Check("changed phone blocks import", SyncManager.ManualAsync(false, latest).Result == Result.Changed);
            Check("nothing committed", !SyncManager.Pending && SteamCloudClient.BatchesBegun == 0);
        });
        Case("Compared download with unchanged files is staged", () =>
        {
            SetCloud(PROG, Progress(7, 1));
            var result = SyncManager.CompareAsync().Result;
            Check("new phone", result.comparison.Phone.Updated == null && result.comparison.Upload.Count == 0);
            Check("confirmed", SyncManager.ManualAsync(false, result.comparison).Result == Result.Ready);
        });

        Case("Read only import leaves the cloud unchanged", () =>
        {
            File.Delete(Path.Combine(ProjectSettings.UserDir,"two-way"));
            SetCloud(PROG, Progress(42, 3, "A")); SetLocal(PREFS, "{}");
            Boot();
            Check("cloud progress imported", Local(PROG) == Cloud(PROG));
            Check("no write", Cloud(PREFS)==null && SteamCloudClient.BatchesBegun==0);
        });
        Case("S1 played on PC, phone unchanged -> boot pulls before the game loads", () =>
        {
            Baseline((PROG, Progress(10, 1, "A")));
            SetCloud(PROG, Progress(20, 2, "A", "B"));
            Boot();
            Check("local = cloud", Local(PROG) == Cloud(PROG));
            Check("old local backed up", BackupExists(PROG, "local"));
        });

        Case("S2 played on phone, cloud unchanged -> push uploads", () =>
        {
            Baseline((PROG, Progress(10, 1, "A")));
            SetLocal(PROG, Progress(15, 2, "A", "C"));
            Run("Push");
            Check("cloud = local", Cloud(PROG) == Local(PROG));
        });

        Case("S3 both changed, phone lacks cloud unlocks (older build) -> not uploaded", () =>
        {
            Baseline((PROG, Progress(10, 1, "A")));
            SetCloud(PROG, Progress(12, 2, "A", "NEW_BETA_CARD"));
            SetLocal(PROG, Progress(30, 3, "A", "C"));
            Run("Push");
            Check("cloud untouched", Cloud(PROG) == Progress(12, 2, "A", "NEW_BETA_CARD"));
            Check("phone copy kept aside", BackupExists(PROG, "unpushed"));
        });

        Case("S3b both changed, phone is a superset -> uploaded, cloud copy backed up", () =>
        {
            Baseline((PROG, Progress(10, 1, "A")));
            SetCloud(PROG, Progress(12, 2, "A", "B"));
            SetLocal(PROG, Progress(30, 3, "A", "B", "C"));
            Run("Push");
            Check("cloud = local", Cloud(PROG) == Local(PROG));
            Check("cloud backed up", BackupExists(PROG, "cloud"));
        });

        Case("S4 run ended on phone -> push deletes the cloud run", () =>
        {
            Baseline((RUN, Run(100, 110)));
            SetLocal(RUN, null);
            Run("Push");
            Check("cloud run gone", Cloud(RUN) == null, string.Join(",", SteamCloudClient.Calls));
            Run("BootLive");
            Check("not resurrected on next boot", Local(RUN) == null);
        });

        Case("S5 run ended on PC -> phone retires its stale copy instead of re-uploading", () =>
        {
            Baseline((RUN, Run(100, 110)));
            SetCloud(RUN, null);
            Run("BootLive");
            Check("local run retired", Local(RUN) == null);
            Check("retired copy backed up", BackupExists(RUN, "retired"));
            Check("cloud still has no run", Cloud(RUN) == null);
        });

        Case("S5b run ended on PC, phone kept playing it -> both changed, newer save kept", () =>
        {
            Baseline((RUN, Run(100, 110)));
            SetCloud(RUN, null);
            SetLocal(RUN, Run(100, 150));
            Run("Push");
            Check("phone's continued run uploaded", Cloud(RUN) == Run(100, 150));
        });

        Case("S6 phone has no run, PC started a new one -> pulled, not deleted", () =>
        {
            Baseline((RUN, Run(100, 110)));
            SetLocal(RUN, null); Run("Push");        // phone run ended -> cloud cleared
            SetCloud(RUN, Run(200, 210));             // new run on PC
            Run("BootLive");
            Check("new PC run pulled", Local(RUN) == Run(200, 210));
            Check("cloud kept", Cloud(RUN) == Run(200, 210));
        });

        Case("S7 run quarantined as corrupt by the game -> restored from cloud, not deleted", () =>
        {
            Baseline((RUN, Run(100, 110)));
            SetLocal(RUN, null);
            Thread.Sleep(1100);
            File.WriteAllText(LocalFile("profile1/saves/current_run.1790000001.JSN.corrupt"), "garbage");
            Run("BootLive");
            Check("cloud run kept", Cloud(RUN) == Run(100, 110), string.Join(",", SteamCloudClient.Calls));
            Check("local restored", Local(RUN) == Run(100, 110));
        });

        Case("S8 game already loaded saves -> no live file written", () =>
        {
            Baseline((PROG, Progress(10, 1, "A")));
            SetCloud(PROG, Progress(20, 2, "A", "B"));
            SetStatic("_liveWindowClosed", true);
            Run("BootLive");
            Check("local untouched", Local(PROG) == Progress(10, 1, "A"));
        });

        Case("S9 push never writes local files", () =>
        {
            Baseline((PROG, Progress(10, 1, "A")));
            SetCloud(PROG, Progress(20, 2, "A", "B"));
            Run("Push");
            Check("local untouched", Local(PROG) == Progress(10, 1, "A"));
            Check("cloud untouched", Cloud(PROG) == Progress(20, 2, "A", "B"));
        });

        Case("S10 zip left by an old build locally -> replaced from cloud", () =>
        {
            SetCloud(PROG, Progress(10, 1, "A"));
            Directory.CreateDirectory(Path.GetDirectoryName(LocalFile(PROG)));
            File.WriteAllBytes(LocalFile(PROG), new byte[] { 0x50, 0x4B, 3, 4, 9, 9 });
            Boot();
            Check("local is the cloud save", Local(PROG) == Progress(10, 1, "A"));
        });

        Case("S11 prefs changed on phone -> pushed", () =>
        {
            Baseline((PREFS, "{\"fast_mode\":0}"), (PROF, "{\"last_profile\":1}"));
            SetLocal(PREFS, "{\"fast_mode\":2}");
            Run("Push");
            Check("cloud prefs updated", Cloud(PREFS) == "{\"fast_mode\":2}");
        });

        Case("S12 manifest from the old timestamp format is ignored (no deletion)", () =>
        {
            SetCloud(RUN, Run(100, 110));
            File.WriteAllText(Path.Combine(ProjectSettings.UserDir, "sync_manifest.txt"), "1790000000\tprofile1/saves/current_run.save\n");
            Run("BootLive");
            Check("cloud run kept", Cloud(RUN) != null);
            Check("pulled", Local(RUN) == Run(100, 110));
        });

        Case("S13 expired login -> nothing touched, status says auth", () =>
        {
            SetCloud(PROG, Progress(20, 2, "A"));
            SteamCloudClient.LogonResult = 15;
            Check("run reports failure", !Run("BootLive"));
            Check("nothing pulled", Local(PROG) == null);
            Check("status auth", File.ReadAllText(Path.Combine(ProjectSettings.UserDir, "sync_status.txt")).StartsWith("auth"));
        });

        Case("S14 device-local files are never uploaded", () =>
        {
            SetLocal("settings.save", "{}"); SetLocal("profile1/replays/latest.mcr", "{}");
            SetLocal(PROG + ".backup", "{}"); SetLocal("profile1/saves/current_run.1.JSN.corrupt", "{}");
            Run("Push");
            Check("no uploads", !SteamCloudClient.Calls.Any(c => c.StartsWith("up ")), string.Join(",", SteamCloudClient.Calls));
        });

        Case("S15 run history: new phone run uploaded, PC runs downloaded after the live window", () =>
        {
            SetLocal(HIST, "{\"win\":true}");
            SetCloud("profile1/saves/history/1790000999.run", "{\"win\":false}");
            SetStatic("_liveWindowClosed", true);
            Run("BootHistory");
            Check("phone run uploaded", Cloud(HIST) == "{\"win\":true}");
            Check("PC run downloaded", Local("profile1/saves/history/1790000999.run") == "{\"win\":false}");
        });

        Case("S16 half-written save during push -> skipped, never uploaded", () =>
        {
            Baseline((PROG, Progress(10, 1, "A")));
            SetLocal(PROG, "{\"floors_climbed\":1");
            Run("Push");
            Check("cloud untouched", Cloud(PROG) == Progress(10, 1, "A"));
        });

        Case("S17 idempotent: second sync with nothing changed does nothing", () =>
        {
            Baseline((PROG, Progress(10, 1, "A")), (RUN, Run(1, 2)), (PREFS, "{}"), (HIST, "{}"));
            Run("Push"); Run("BootLive");
            Check("no transfers", !SteamCloudClient.Calls.Any(), string.Join(",", SteamCloudClient.Calls));
        });

        Case("S18 Steam busy (TooManyPending) -> nothing lost, retried next time", () =>
        {
            Baseline((PROG, Progress(10, 1, "A")), (RUN, Run(100, 110)));
            SetLocal(PROG, Progress(15, 2, "A", "C"));
            SetLocal(RUN, null);
            SteamCloudClient.Busy = true;
            Run("Push");
            Check("cloud untouched while busy", Cloud(PROG) == Progress(10, 1, "A") && Cloud(RUN) == Run(100, 110));
            SteamCloudClient.Busy = false;
            Run("Push");
            Check("progress pushed on retry", Cloud(PROG) == Local(PROG));
            Check("ended run deleted on retry", Cloud(RUN) == null);
        });

        Case("S19 every batch that is opened is completed", () =>
        {
            Baseline((PROG, Progress(10, 1, "A")));
            SetLocal(PROG, Progress(11, 1, "A")); SetLocal(HIST, "{}");
            Run("Push");
            Check("one batch", SteamCloudClient.BatchesBegun == 1, $"begun {SteamCloudClient.BatchesBegun}");
            Check("closed", SteamCloudClient.OpenBatches == 0, $"open {SteamCloudClient.OpenBatches}");
            Check("no batch when nothing to write", RunAndCountBatches() == 0);
        });

        Case("S20 cloud history full: new phone runs uploaded, oldest cloud runs forgotten, cap kept", () =>
        {
            for (int i = 1; i <= 100; i++) { var r = $"profile1/saves/history/{1700000000 + i}.run"; SetLocal(r, "{\"r\":" + i + "}"); SetCloud(r, "{\"r\":" + i + "}"); }
            Run("BootHistory");
            for (int i = 101; i <= 103; i++) SetLocal($"profile1/saves/history/{1700000000 + i}.run", "{\"r\":" + i + "}");
            Run("Push");
            int n = SteamCloudClient.Cloud.Keys.Count(k => k.Contains("/history/"));
            Check("cloud stays at 100", n == 100, $"n={n}");
            Check("newest uploaded", Cloud("profile1/saves/history/1700000103.run") != null);
            Check("oldest forgotten", Cloud("profile1/saves/history/1700000001.run") == null);
            Check("oldest kept on the phone", Local("profile1/saves/history/1700000001.run") != null);
            Check("forget, not delete", SteamCloudClient.Calls.Any(c => c.StartsWith("forget ")) && !SteamCloudClient.Calls.Any(c => c.StartsWith("del ")));
        });

        Case("S21 run forgotten by the PC is not re-uploaded", () =>
        {
            Baseline((HIST, "{\"r\":1}"));
            SetCloud(HIST, null);          // PC trimmed it
            Run("Push");
            Check("not re-uploaded", Cloud(HIST) == null, string.Join(",", SteamCloudClient.Calls));
            Check("still on the phone", Local(HIST) != null);
        });

        Case("S22 old phone-only runs outside the cloud window are not uploaded", () =>
        {
            for (int i = 1; i <= 100; i++) SetCloud($"profile1/saves/history/{1790000000 + i}.run", "{\"r\":" + i + "}");
            SetLocal("profile1/saves/history/1600000000.run", "{\"old\":1}");
            Run("Push");
            Check("old run not uploaded", Cloud("profile1/saves/history/1600000000.run") == null);
            Check("no forgets needed", !SteamCloudClient.Calls.Any(c => c.StartsWith("forget ")), string.Join(",", SteamCloudClient.Calls.Take(3)));
        });

        Case("S23 cloud still holds a finished run, no manifest -> deleted in cloud, not pulled", () =>
        {
            SetCloud(RUN, Run(1790264676, 1790266020));
            SetCloud("profile1/saves/history/1790264676.run", "{\"win\":false}");
            Run("BootLive");
            Check("not pulled", Local(RUN) == null);
            Check("deleted in cloud", Cloud(RUN) == null, string.Join(",", SteamCloudClient.Calls));
        });

        Case("S24 stale finished run on the device and in the cloud -> both removed", () =>
        {
            SetLocal("profile1/saves/history/1790264676.run", "{\"win\":false}");
            SetLocal(RUN, Run(1790264676, 1790266020)); SetCloud(RUN, Run(1790264676, 1790266020));
            Run("BootLive");
            Check("local retired", Local(RUN) == null);
            Check("cloud deleted", Cloud(RUN) == null);
        });

        Case("S25 cloud holds a finished run, device has a new live run -> device run uploaded", () =>
        {
            SetCloud(RUN, Run(1790264676, 1790266020)); SetCloud("profile1/saves/history/1790264676.run", "{}");
            SetLocal(RUN, Run(1790300000, 1790300100));
            Run("Push");
            Check("new run in cloud", Cloud(RUN) == Run(1790300000, 1790300100));
            Check("local kept", Local(RUN) == Run(1790300000, 1790300100));
        });

        Case("S26 a live run (no history record) is untouched by the rule", () =>
        {
            SetCloud(RUN, Run(1790300000, 1790300100));
            SetCloud("profile1/saves/history/1790264676.run", "{}");
            Run("BootLive");
            Check("pulled as usual", Local(RUN) == Run(1790300000, 1790300100));
        });

        Console.WriteLine($"\n{_pass} passed, {_fail} failed");
        return _fail;
    }
}
