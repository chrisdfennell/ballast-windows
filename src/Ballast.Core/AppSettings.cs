// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/AppSettings.swift.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ballast.Core;

public enum ContainerSortOrder { Status, Name }

/// <summary>
/// User configuration, persisted as JSON in %APPDATA%\Ballast\settings.json.
/// Note what isn't here: no password, token or key material. The SSH transport
/// leans on the user's existing key and agent.
/// </summary>
public sealed class AppSettings
{
    /// <summary>The NASes Ballast watches. 1.1 kept a single one's fields at the top level; Load moves those here.</summary>
    public List<NasProfile> Nases { get; set; } = [];
    public bool AutoRefreshEnabled { get; set; } = true;
    public double RefreshIntervalSeconds { get; set; } = 30;
    /// <summary>Global shortcut, e.g. "Ctrl+Alt+B". Empty means none.</summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+B";
    /// <summary>Off by default, as in the original: a probe can report a service as degraded for reasons unrelated to it.</summary>
    public bool ProbeEnabled { get; set; }
    public bool HideProjectNames { get; set; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter<ContainerSortOrder>))]
    public ContainerSortOrder SortOrder { get; set; } = ContainerSortOrder.Status;
    /// <summary>Hidden by "&lt;NAS id&gt;/&lt;name&gt;" (<see cref="NasProfile.Key"/>), never by container id: that changes every time a container is recreated.</summary>
    public HashSet<string> HiddenContainers { get; set; } = [];
    public bool NotifyOnUnexpectedExit { get; set; }
    /// <summary>Keyed like <see cref="HiddenContainers"/>.</summary>
    public HashSet<string> MutedContainers { get; set; } = [];
    /// <summary>One of the two settings that send anything off the local network.</summary>
    public bool ImageUpdateChecksEnabled { get; set; } = true;
    /// <summary>The other: asks GitHub once a day whether a newer Ballast is out.</summary>
    public bool CheckForAppUpdates { get; set; } = true;
    public DateTimeOffset? LastAppUpdateCheck { get; set; }
    /// <summary>The newest Ballast version already notified about, so each gets one notification.</summary>
    public string NotifiedAppVersion { get; set; } = "";
    /// <summary>The latest release GitHub named at the last check, so a restart still shows it without asking again.</summary>
    public string KnownAppReleaseTag { get; set; } = "";
    public string KnownAppReleaseUrl { get; set; } = "";
    /// <summary>A NAS filesystem this full, in percent, gets a banner and a notification.</summary>
    public int DiskWarningPercent { get; set; } = 90;
    public bool HasCompletedOnboarding { get; set; }
    public bool StartWithWindows { get; set; }

    [JsonIgnore] public bool IsConfigured => Nases.Any(n => n.IsConfigured);

    /// <summary>The first NAS, added blank when there is none yet.</summary>
    // shortcut: the app shows one NAS until it has a section per NAS; then it uses Nases itself.
    [JsonIgnore]
    public NasProfile Primary
    {
        get
        {
            if (Nases.Count == 0) Nases.Add(new NasProfile());
            return Nases[0];
        }
    }

    [JsonIgnore] public string? FilePath { get; private set; }

    /// <summary>Where Core reports what it shrugged off (a failed rename or copy); the app points it at its log.</summary>
    public static Action<string, Exception> ReportError { get; set; } = (_, _) => { };

    /// <summary>The file on disk still has 1.1/1.2's shape: the first save keeps a copy of it for going back.</summary>
    private bool _legacyOnDisk;

    public const string LegacyCopyName = "settings-1.2.json";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string DefaultDirectory(bool demo = false)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ballast");
        return demo ? Path.Combine(root, "demo") : root;
    }

    public static AppSettings Load(string path)
    {
        AppSettings settings;
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                settings = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
                // 1.1's connection fields sit at the top level under NasProfile's names. Nases, when there, wins.
                if (settings.Nases.Count == 0 && JsonSerializer.Deserialize<NasProfile>(json, Options) is { IsConfigured: true } legacy)
                {
                    settings.Migrate(legacy, Path.GetDirectoryName(path) ?? "");
                    settings._legacyOnDisk = true;
                }
            }
            else settings = new AppSettings();
        }
        catch
        {
            settings = new AppSettings();
        }
        // Bare names are from 1.1, when there was one NAS.
        if (settings.Nases.Count > 0)
        {
            var first = settings.Nases[0];
            settings.HiddenContainers = settings.HiddenContainers.Select(n => n.Contains('/') ? n : first.Key(n)).ToHashSet();
            settings.MutedContainers = settings.MutedContainers.Select(n => n.Contains('/') ? n : first.Key(n)).ToHashSet();
        }
        settings.FilePath = path;
        return settings;
    }

    /// <summary>
    /// Makes 1.1's single NAS the first profile. Nothing is written here: the file takes the new shape at the next save.
    /// Its history.json becomes that profile's history file, once.
    /// </summary>
    private void Migrate(NasProfile legacy, string directory)
    {
        // The same id at every load until that save, so the history renamed to it is found again.
        legacy.Id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(legacy.SshDestination.Trim())).AsSpan(0, 16)).ToString("N");
        legacy.Name = legacy.EffectiveLanHost;
        Nases.Add(legacy);
        try
        {
            var old = Path.Combine(directory, "history.json");
            var mine = Path.Combine(directory, legacy.HistoryFileName);
            if (File.Exists(old) && !File.Exists(mine)) File.Move(old, mine);
        }
        catch (Exception e)
        {
            // The history stays in history.json; a failed rename never costs the settings.
            ReportError("Moving history.json to this NAS's history file", e);
        }
    }

    public void Save()
    {
        if (FilePath is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            if (_legacyOnDisk) KeepLegacyCopy();
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch
        {
            // Settings that fail to save are kept in memory for this session.
        }
    }

    /// <summary>
    /// Ballast 1.2 can't read the list of NASes (and its own save would drop it), so before the first save in the
    /// new shape the old file is kept as settings-1.2.json: renamed back to settings.json, 1.2 has its connection again.
    /// </summary>
    private void KeepLegacyCopy()
    {
        _legacyOnDisk = false;
        try
        {
            var copy = Path.Combine(Path.GetDirectoryName(FilePath)!, LegacyCopyName);
            if (!File.Exists(copy)) File.Copy(FilePath!, copy);
        }
        catch (Exception e)
        {
            ReportError($"Keeping the old settings as {LegacyCopyName}", e);
        }
    }
}
