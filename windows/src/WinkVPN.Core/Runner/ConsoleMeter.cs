using System.Text.Json.Serialization;
using WinkVPN.Core.Models;

namespace WinkVPN.Core.Runner;

public sealed class ClashConnection
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("metadata")]
    public ClashConnectionMeta Metadata { get; set; } = new();

    [JsonPropertyName("chains")]
    public List<string> Chains { get; set; } = [];

    [JsonPropertyName("download")]
    public long Download { get; set; }

    [JsonPropertyName("upload")]
    public long Upload { get; set; }
}

public sealed class ClashConnectionMeta
{
    [JsonPropertyName("sourceIP")]
    public string SourceIp { get; set; } = "";

    [JsonPropertyName("network")]
    public string Network { get; set; } = "";
}

public sealed class ClashConnectionsResponse
{
    [JsonPropertyName("connections")]
    public List<ClashConnection>? Connections { get; set; }
}

public readonly record struct ByteCounters(long Download, long Upload);

public static class ConsoleMeter
{
    public static (ConsoleStats Stats, Dictionary<string, ByteCounters> Current) MeasureConsole(
        string ip,
        IReadOnlyList<ClashConnection> rows,
        Dictionary<string, ByteCounters>? previous,
        TimeSpan interval,
        Dictionary<string, long> peaks)
    {
        var current = new Dictionary<string, ByteCounters>(StringComparer.Ordinal);
        var rates = new Dictionary<string, long>(StringComparer.Ordinal);
        var stats = new ConsoleStats
        {
            Peaks = new Dictionary<string, long>(StringComparer.Ordinal),
            Transfers = new Dictionary<string, TransferStats>(StringComparer.Ordinal),
        };

        foreach (var row in rows)
        {
            var download = row.Chains.Contains("download_proxy");
            if (row.Metadata.SourceIp != ip || row.Chains.Count < 2 || !(download || row.Chains.Contains("proxy")))
                continue;

            if (download) stats.DownloadActive++;
            current[row.Id] = new ByteCounters(row.Download, row.Upload);

            switch (row.Metadata.Network)
            {
                case "tcp": stats.Tcp++; break;
                case "udp": stats.Udp++; break;
            }

            if (previous is not null && previous.TryGetValue(row.Id, out var last) && interval > TimeSpan.Zero)
            {
                var secs = interval.TotalSeconds;
                if (row.Download > last.Download)
                {
                    var tag = row.Chains[0];
                    var delta = row.Download - last.Download;
                    rates[tag] = rates.GetValueOrDefault(tag) + (long)(delta / secs);
                    var transfer = stats.Transfers.GetValueOrDefault(tag) ?? new TransferStats();
                    transfer.Bytes += delta;
                    transfer.Millis = (long)interval.TotalMilliseconds;
                    stats.Transfers[tag] = transfer;
                    stats.Bytes += delta;
                }
                var upDelta = Math.Max(0, row.Upload - last.Upload);
                stats.UpBps += (long)(upDelta / secs);
            }
        }

        if (stats.Bytes > 0) stats.Measured = interval;
        stats.Active = current.Count;
        stats.Seen = stats.Active > 0;

        foreach (var (tag, rate) in rates)
        {
            stats.DownBps += rate;
            peaks[tag] = Math.Max(peaks.GetValueOrDefault(tag), rate);
        }
        foreach (var (tag, rate) in peaks)
            stats.Peaks[tag] = rate;

        return (stats, current);
    }

    public static void Record(ConsoleStats stats, DateTimeOffset now, ConsoleStats? previous)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        if (previous is not null)
        {
            stats.MatchPinned = previous.MatchPinned;
            var gap = nowMs - previous.LastUdp;
            if (previous.Udp > 0 && gap > 0 && gap <= 2500)
                stats.UdpRun = previous.UdpRun;

            stats.LastActive = previous.LastActive;
            stats.LastUdp = previous.LastUdp;
            stats.Measured += previous.Measured;
            stats.Bytes += previous.Bytes;

            stats.Transfers ??= new Dictionary<string, TransferStats>(StringComparer.Ordinal);
            if (previous.Transfers is not null)
            {
                foreach (var (tag, prev) in previous.Transfers)
                {
                    if (!stats.Transfers.TryGetValue(tag, out var cur))
                        cur = new TransferStats();
                    cur.Bytes += prev.Bytes;
                    cur.Millis += prev.Millis;
                    stats.Transfers[tag] = cur;
                }
            }

            var cutoff = now.AddMinutes(-1).ToUnixTimeMilliseconds();
            var prevHistory = previous.History;
            var keepStart = 0;
            while (keepStart < prevHistory.Count && prevHistory[keepStart].At <= cutoff)
                keepStart++;
            var keepCount = prevHistory.Count - keepStart;
            stats.History = new List<TrafficSample>(keepCount + 1);
            for (var i = keepStart; i < prevHistory.Count; i++)
                stats.History.Add(prevHistory[i]);
        }

        if (stats.Udp > 0)
        {
            stats.UdpRun++;
            stats.MatchPinned = stats.MatchPinned || stats.UdpRun >= 8;
            stats.LastUdp = nowMs;
        }
        if (stats.Active > 0)
            stats.LastActive = nowMs;

        if (stats.Measured > TimeSpan.Zero)
            stats.AverageBps = (long)(stats.Bytes / stats.Measured.TotalSeconds);

        stats.Seen = stats.LastActive != 0;
        stats.History.Add(new TrafficSample { At = nowMs, Down = stats.DownBps, Up = stats.UpBps });
    }
}
