// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/AppSettings.swift.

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
    /// <summary>ssh destination — user@host, or a Host alias from %USERPROFILE%\.ssh\config.</summary>
    public string SshDestination { get; set; } = "";
    /// <summary>Hostname used to build service URLs on the local network.</summary>
    public string LanHost { get; set; } = "";
    /// <summary>Hostname used when the LAN one doesn't answer — typically a Tailscale name.</summary>
    public string RemoteHost { get; set; } = "";
    public string AgentPath { get; set; } = SshContainerSource.DefaultAgentPath;
    [JsonConverter(typeof(JsonStringEnumConverter<AgentMode>))]
    public AgentMode AgentMode { get; set; } = AgentMode.Installed;
    public bool UseSudo { get; set; } = true;
    /// <summary>Which NAS this is; picks the defaults above and the setup help shown.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<NasType>))]
    public NasType NasType { get; set; } = NasType.Synology;
    /// <summary>Blank means Windows' own OpenSSH client.</summary>
    public string SshExecutable { get; set; } = "";
    /// <summary>Port used only to test which hostname is reachable.</summary>
    public int ReachabilityPort { get; set; } = 22;
    public bool AutoRefreshEnabled { get; set; } = true;
    public double RefreshIntervalSeconds { get; set; } = 30;
    /// <summary>Global shortcut, e.g. "Ctrl+Alt+B". Empty means none.</summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+B";
    /// <summary>Off by default, as in the original: a probe can report a service as degraded for reasons unrelated to it.</summary>
    public bool ProbeEnabled { get; set; }
    public bool HideProjectNames { get; set; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter<ContainerSortOrder>))]
    public ContainerSortOrder SortOrder { get; set; } = ContainerSortOrder.Status;
    /// <summary>Hidden by name: an id changes every time a container is recreated.</summary>
    public HashSet<string> HiddenContainers { get; set; } = [];
    public bool NotifyOnUnexpectedExit { get; set; }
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

    [JsonIgnore] public bool IsConfigured => SshDestination.Trim().Length > 0;

    /// <summary>If only an ssh destination was given, derive the LAN hostname from it.</summary>
    [JsonIgnore]
    public string EffectiveLanHost
    {
        get
        {
            if (LanHost.Trim().Length > 0) return LanHost.Trim();
            var destination = SshDestination.Trim();
            // Setup saves ssh://user@host:port when SSH isn't on port 22. Links need the host alone.
            if (destination.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(destination, UriKind.Absolute, out var uri) && uri.Host.Length > 0)
                return uri.Host;
            var at = destination.LastIndexOf('@');
            return at >= 0 ? destination[(at + 1)..] : destination;
        }
    }

    [JsonIgnore] public string? FilePath { get; private set; }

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
            settings = File.Exists(path)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings()
                : new AppSettings();
        }
        catch
        {
            settings = new AppSettings();
        }
        settings.FilePath = path;
        return settings;
    }

    public void Save()
    {
        if (FilePath is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch
        {
            // Settings that fail to save are kept in memory for this session.
        }
    }
}
