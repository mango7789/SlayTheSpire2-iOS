using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public sealed partial class SyncManager
{
    public sealed record Slot(int Number, bool Exists, DateTime? Updated, long? Seconds, long? Floor, int History);

    static string SlotPrefix(int number) => $"profile{number}/saves/";

    static Slot[] Profiles(Dictionary<string,long> times, Func<string, byte[]> read)
    {
        var result = new Slot[3];
        for (int i = 1; i <= result.Length; i++)
        {
            string prefix = SlotPrefix(i);
            var names = times.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            long latest = names.Select(name => times[name]).DefaultIfEmpty().Max();
            long? seconds = null, floor = null;
            foreach (string path in names.Where(k => !IsHistory(k)))
            {
                byte[] data = read(path);
                if (!IsValidSave(data)) throw new InvalidDataException("Invalid profile data");
                using var doc = JsonDocument.Parse(data);
                if (IsRunFile(path)) floor = Floors(doc.RootElement);
                else if (doc.RootElement.TryGetProperty("total_playtime", out _)) seconds = Num(doc.RootElement, "total_playtime");
            }
            result[i-1] = new Slot(i, names.Length > 0,
                latest > 0 ? DateTimeOffset.FromUnixTimeSeconds(latest).LocalDateTime : null,
                seconds, floor, names.Count(IsHistory));
        }
        return result;
    }

    static Dictionary<string,long> PhoneTimes() => LocalNames().ToDictionary(path => path,
        path => new DateTimeOffset(File.GetLastWriteTimeUtc(LocalPath(path))).ToUnixTimeSeconds());

    public static Task<Slot[]> PhoneSlotsAsync() =>
        Task.Run(() => Profiles(PhoneTimes(), path => File.ReadAllBytes(LocalPath(path))));

    // Read at most the six live files into memory. History entries need only metadata.
    static async Task ReadDetails(Comparison preview, Dictionary<string,long> times,
        SteamCloudClient cli, CancellationToken ct)
    {
        var local = new Dictionary<string,byte[]>();
        var remote = new Dictionary<string,byte[]>();
        foreach (var (path, hash) in preview.LocalFiles)
        {
            if (IsHistory(path)) continue;
            var bytes = File.ReadAllBytes(LocalPath(path));
            if (Sha1Hex(bytes) != hash) throw new InvalidDataException("Local file changed");
            local.Add(path, bytes);
        }
        foreach (var (path, hash) in preview.CloudFiles)
        {
            if (IsHistory(path)) continue;
            var bytes = preview.LocalFiles.GetValueOrDefault(path) == hash
                ? local[path] : await cli.DownloadAsync(APPID, path, ct);
            if (bytes == null || Sha1Hex(bytes) != hash) throw new InvalidDataException("Cloud file changed");
            remote.Add(path, bytes);
        }
        preview.PhoneSlots = Profiles(PhoneTimes(), path => local[path]);
        preview.CloudSlots = Profiles(times, path => remote[path]);
    }
}
