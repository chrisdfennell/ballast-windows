// Ballast for Windows — GPL-3.0.

using System.Text.Json.Serialization;

namespace Ballast.Core;

/// <summary>
/// One NAS: how to reach it and how to run the agent there. Saved in <see cref="AppSettings.Nases"/>.
/// The property names are the ones 1.1 kept at the top of settings.json, which is how those migrate.
/// </summary>
public sealed class NasProfile
{
    /// <summary>Stays the same for the life of this NAS: keys its history file and its hidden and muted containers.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>What Ballast calls this NAS.</summary>
    public string Name { get; set; } = "";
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

    /// <summary>The name shown for this NAS: its Name, else its host.</summary>
    [JsonIgnore] public string DisplayName => Name.Trim().Length > 0 ? Name.Trim() : EffectiveLanHost;

    /// <summary>This NAS's downtime history, next to settings.json.</summary>
    [JsonIgnore] public string HistoryFileName => $"history-{Id}.json";

    /// <summary>How a container of this NAS is named in the hidden and muted sets.</summary>
    public string Key(string containerName) => $"{Id}/{containerName}";
}
