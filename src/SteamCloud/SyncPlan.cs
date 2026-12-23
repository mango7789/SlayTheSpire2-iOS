using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

public sealed partial class SyncManager
{
    // Paths displayed in a row always use the phone slot. Translate at the Steam boundary.
    public sealed class Pairing
    {
        readonly int[] _right;
        public int Selected { get; }
        public static readonly Pairing Default = new(new[] { 1, 2, 3 }, 7);
        public Pairing(int[] right, int selected)
        {
            if (right.Length != 3 || !right.Order().SequenceEqual(new[] { 1, 2, 3 }) || selected is < 0 or > 7)
                throw new ArgumentException("Expected three distinct Steam profiles");
            _right = (int[])right.Clone();
            Selected = selected;
        }
        public int CloudSlot(int phone) => _right[phone-1];
        public bool Includes(int phone) => (Selected & (1 << (phone-1))) != 0;
        public Pairing WithSelection(int mask) => new(_right, mask);
        public Pairing Toggle(int phone) => new(_right, Selected ^ (1 << (phone-1)));
        public Pairing Swap(int a, int b)
        {
            if (a == b) return this;
            int[] map = (int[])_right.Clone();
            (map[a-1], map[b-1]) = (map[b-1], map[a-1]);
            return new(map, Selected & ~(1 << (a-1)) & ~(1 << (b-1)));
        }
        internal string Remote(string local) => WithSlot(local, CloudSlot(Number(local)));
        internal string Local(string remote) => WithSlot(remote, Array.IndexOf(_right, Number(remote)) + 1);
        internal string Anchor(string local) => Key(local, CloudSlot(Number(local)));
    }
    static int Number(string path) => path[7] - '0';
    static string WithSlot(string path, int slot) => "profile" + slot + path.Substring(8);
    static string Key(string local, int remote) => remote == Number(local) ? local : remote + ":" + local;
    static bool ValidKey(string key) => PlayFile(key) ||
        (key.Length > 2 && key[0] is >= '1' and <= '3' && key[1] == ':' && PlayFile(key.Substring(2)));
    // Only agreed mutable files are anchors. Histories are immutable and never replaced.
    static string BasePath(ulong account) => Path.Combine(PrivateRoot, $"manual-base-{account}");
    static Dictionary<string, string> Agreed(ulong account)
    {
        var result = new Dictionary<string, string>();
        if (File.Exists(BasePath(account)))
            foreach (var line in File.ReadAllLines(BasePath(account)))
            {
                var pair = line.Split(' ');
                if (pair.Length != 2 || !ValidKey(pair[0]) || pair[1].Length != 40)
                    throw new InvalidDataException("Invalid sync base");
                result.Add(pair[0], pair[1]);
            }
        return result;
    }

    // A matching save can be in a different numbered slot. Keep the two slot
    // numbers in the key so a different pairing never inherits its baseline.
    static IEnumerable<KeyValuePair<string, string>> MatchedFiles(
        Dictionary<string,string> local, Dictionary<string,string> cloud)
    {
        foreach (var (path, hash) in local)
        {
            if (IsHistory(path)) continue;
            for (int remote = 1; remote <= 3; remote++)
                if (cloud.GetValueOrDefault(WithSlot(path, remote)) == hash)
                    yield return KeyValuePair.Create(Key(path, remote), hash);
        }
    }

    static void Remember(ulong account, IEnumerable<KeyValuePair<string,string>> matches,
        Dictionary<string,string> local = null, Dictionary<string,string> cloud = null)
    {
        var known = Agreed(account);
        bool changed = false;
        if (local != null && cloud != null)
            foreach (var key in known.Keys.ToArray())
            {
                string path = key[1] == ':' ? key.Substring(2) : key;
                string remote = key[1] == ':' ? WithSlot(path, key[0] - '0') : path;
                if (!local.ContainsKey(path) && !cloud.ContainsKey(remote))
                    changed |= known.Remove(key);
            }
        foreach (var (path, hash) in matches)
        {
            if (IsHistory(path) || known.GetValueOrDefault(path) == hash) continue;
            known[path] = hash;
            changed = true;
        }
        if (changed) AtomicWrite(BasePath(account), Encoding.UTF8.GetBytes(
            string.Join("\n", known.Select(x => x.Key + " " + x.Value))));
    }

    public enum Problem { None, BothChanged, UncertainTime, DifferentHistory, MissingSave, SplitProgress }

    public sealed class Plan
    {
        internal readonly HashSet<string> Up = new(), Down = new();
        public int Uploads => Up.Count;
        public int Downloads => Down.Count;
        public int Replacements { get; }
        public int LocalOnly { get; }
        public bool UsedTime { get; private set; }
        public Problem Conflict { get; private set; }
        public string ConflictProfile { get; private set; }
        public enum State { Equal, Upload, Download, Both, LocalOnly, Conflict }
        readonly HashSet<int> blocked = new(), readOnly = new();
        public State ForSlot(int number)
        {
            if (blocked.Contains(number)) return State.Conflict;
            string prefix = SlotPrefix(number);
            bool up = Up.Any(k => k.StartsWith(prefix, StringComparison.Ordinal));
            bool down = Down.Any(k => k.StartsWith(prefix, StringComparison.Ordinal));
            if (up && down) return State.Both;
            if (up) return State.Upload;
            if (down) return State.Download;
            return readOnly.Contains(number) ? State.LocalOnly : State.Equal;
        }
        internal Plan(Comparison comparison, Dictionary<string, long> times)
        {
            var route = comparison.Route;
            var local = comparison.LocalFiles;
            var remote = comparison.CloudFiles.ToDictionary(kv => route.Local(kv.Key), kv => kv.Value);
            var known = comparison.Anchors;
            bool allowUpload = comparison.UploadAllowed;
            var slotDirection = new Dictionary<string,bool>();
            foreach (var path in local.Keys.Union(remote.Keys).OrderBy(x => x, StringComparer.Ordinal))
            {
                if (!route.Includes(Number(path))) continue;
                var left = local.GetValueOrDefault(path);
                var right = remote.GetValueOrDefault(path);
                if (left == right) continue;
                var profile = path.Split('/')[0];
                void Stop(Problem reason)
                {
                    blocked.Add(Number(path));
                    if (Conflict != Problem.None) return;
                    Conflict = reason;
                    ConflictProfile = profile.Substring("profile".Length);
                }
                bool up;
                if (IsHistory(path))
                {
                    if (left != null && right != null) { Stop(Problem.DifferentHistory); continue; }
                    up = left != null;
                }
                else
                {
                    if (known.TryGetValue(route.Anchor(path), out var previous))
                    {
                        // A missing run may have ended. Do not resurrect or delete it.
                        if (left == null || right == null) { Stop(Problem.MissingSave); continue; }
                        if (left != previous && right != previous) { Stop(Problem.BothChanged); continue; }
                        up = right == previous;
                    }
                    else if (left == null || right == null) up = left != null;
                    else if (path.EndsWith("/progress.save", StringComparison.Ordinal) &&
                        InitialDirection(comparison, Number(path)) is bool initial)
                    {
                        // Creating a blank profile on first launch can make it newer than a played save.
                        up = initial;
                    }
                    else
                    {
                        // A first comparison has no common ancestor. Suggest a direction
                        // only from this file's UTC timestamps, never the profile summary.
                        long phone = comparison.LocalTimes.GetValueOrDefault(path);
                        long cloud = times.GetValueOrDefault(route.Remote(path));
                        long future = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300;
                        if (phone <= 0 || cloud <= 0 || phone > future || cloud > future || Math.Abs(phone - cloud) < 2)
                        { Stop(Problem.UncertainTime); continue; }
                        UsedTime = true;
                        up = phone > cloud;
                    }
                    if (slotDirection.TryGetValue(profile, out var other) && other != up)
                    { Stop(Problem.SplitProgress); continue; }
                    slotDirection[profile] = up;
                }
                if (up && !allowUpload)
                {
                    readOnly.Add(Number(path));
                    LocalOnly++;
                    continue;
                }
                if (left != null && right != null) Replacements++;
                (up ? Up : Down).Add(path);
            }
        }

        static bool? InitialDirection(Comparison comparison, int phone)
        {
            var left = comparison.PhoneSlots?[phone - 1];
            var right = comparison.CloudSlots?[comparison.Route.CloudSlot(phone) - 1];
            static bool Fresh(Slot slot) => slot is { Seconds: 0, Floor: null, History: 0 };
            if (Fresh(left) && right?.Seconds > 0) return false;
            if (Fresh(right) && left?.Seconds > 0) return true;
            return null;
        }

        internal bool Matches(Plan other) => Conflict == Problem.None && other.Conflict == Problem.None &&
            LocalOnly == other.LocalOnly && Up.SetEquals(other.Up) && Down.SetEquals(other.Down);
    }
}
