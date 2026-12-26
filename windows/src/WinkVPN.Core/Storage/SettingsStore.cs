using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using WinkVPN.Core.Models;

namespace WinkVPN.Core.Storage;

public readonly record struct SettingsSnapshot(Settings Settings, List<ProxyNode> SanitizedNodes);

public sealed class SettingsStore
{
    private readonly object _lock = new();
    private readonly string _filePath;
    private Settings _settings;
    private List<ProxyNode> _sanitizedNodes;

    public string DataDir { get; }

    public SettingsStore(string? dataDir = null)
    {
        DataDir = string.IsNullOrWhiteSpace(dataDir) ? DefaultDataDir() : dataDir;
        Directory.CreateDirectory(DataDir);
        _filePath = Path.Combine(DataDir, "settings.json");
        _settings = DefaultSettings();
        _sanitizedNodes = [];
        LoadIfExists();
        _sanitizedNodes = BuildSanitizedNodes(_settings.Nodes);
    }

    public static string DefaultDataDir()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            // Check LOCALAPPDATA env var first so isolated test workspaces and portable launches work cleanly.
            var envLocal = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrWhiteSpace(envLocal))
                return Path.Combine(envLocal.Trim(), "WinkVPN");

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
                return Path.Combine(localAppData, "WinkVPN");
        }
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(appData))
            return Path.Combine(appData, "WinkVPN");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".winkvpn");
    }

    private static Settings DefaultSettings() => new()
    {
        Mode = WinkModes.ConsoleOnly,
        HttpPort = 17890,
        ProxyPort = 17891,
        ClashApiPort = 19090,
        Theme = "tide",
    };

    private void LoadIfExists()
    {
        if (!File.Exists(_filePath)) return;
        try
        {
            var raw = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<Settings>(raw, WinkJson.Indented);
            if (loaded is null) return;
            Normalize(loaded);
            _settings = loaded;
        }
        catch (JsonException)
        {
            // Preserve corrupt file for user inspection instead of crashing startup permanently.
            try
            {
                var backup = _filePath + ".corrupt";
                File.Copy(_filePath, backup, overwrite: true);
            }
            catch { }
            _settings = DefaultSettings();
        }
    }

    private static void Normalize(Settings s)
    {
        if (string.IsNullOrEmpty(s.Mode)) s.Mode = WinkModes.ConsoleOnly;
        if (s.HttpPort <= 0) s.HttpPort = 17890;
        if (s.ProxyPort <= 0) s.ProxyPort = 17891;
        if (s.ClashApiPort <= 0) s.ClashApiPort = 19090;
        if (string.IsNullOrEmpty(s.Theme)) s.Theme = "tide";
        s.Automation ??= new AutomationSettings();
        s.Nodes ??= [];
        s.DownloadTag ??= "";
        s.ScenePreset ??= "";
        s.Game ??= "";
        s.ConsoleMac ??= "";
        s.SubUrl ??= "";
        s.SubFormat ??= "";
        s.SelectedTag ??= "";
        s.CustomSwitchIp ??= "";
        s.LastUpdated ??= "";
    }

    private static List<ProxyNode> BuildSanitizedNodes(List<ProxyNode> nodes)
    {
        if (nodes.Count == 0) return [];
        var list = new List<ProxyNode>(nodes.Count);
        foreach (var n in nodes) list.Add(n.Clone(includeSensitive: false));
        return list;
    }

    /// <summary>
    /// Zero-copy read-only snapshot for hot status reads (avoids deep-cloning every node's JsonObject outbound).
    /// Callers MUST NOT mutate the returned Settings or SanitizedNodes instances.
    /// </summary>
    public SettingsSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            return new SettingsSnapshot(_settings, _sanitizedNodes);
        }
    }

    public Settings Get()
    {
        lock (_lock)
        {
            return _settings.Clone();
        }
    }

    public void Update(Action<Settings> mutate)
    {
        lock (_lock)
        {
            var next = _settings.Clone();
            mutate(next);
            Normalize(next);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(next, WinkJson.Indented));
            var tmp = _filePath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, _filePath, overwrite: true);
            _settings = next;
            _sanitizedNodes = BuildSanitizedNodes(next.Nodes);
        }
    }

    public static string NowTimestamp() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
}
