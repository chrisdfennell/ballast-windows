// Ballast for Windows — GPL-3.0. New in the Windows port.
namespace Ballast.Core.Setup;

/// <summary>How setup puts Ballast's public key on the NAS.</summary>
public enum KeyMethod
{
    /// <summary>Added to the account's own authorized_keys (deploy-key.ps1 -Simple).</summary>
    Simple,
    /// <summary>nas/install-key.sh, run with sudo: a root-owned key file and an sshd setting.</summary>
    RootOwned,
    /// <summary>The user pastes it into the NAS's own settings, the only place that NAS keeps keys across reboots.</summary>
    PasteInUi,
}

/// <summary>What setup does on an Inline NAS when Docker needs sudo and sudo asks for a password.</summary>
public enum SudoFallback
{
    None,
    /// <summary>Stop and show <see cref="SetupPlan.SudoRefusedText"/>: the fix is a setting in the NAS's UI.</summary>
    TellUserToAllowInUi,
    /// <summary>Install the agent and its one-script sudo rule, as deploy.ps1 does.</summary>
    SwitchToInstalled,
}

/// <summary>
/// What the setup wizard does for one kind of NAS. Only data: the wizard's pages
/// and the setup run read it, nothing here touches the network.
/// </summary>
public sealed record SetupPlan(
    NasType Nas,
    KeyMethod Key,
    bool InstallAgent,
    SudoFallback Fallback,
    string DefaultUser,
    IReadOnlyList<string> Checklist,
    string? PasteLocation,
    string SudoRefusedText)
{
    const string NoSudo = "This account can't run admin commands (sudo). Use an administrator account.";

    public static SetupPlan For(NasType type) => type switch
    {
        NasType.Synology => Make(type, KeyMethod.RootOwned,
            [
                "SSH is turned on: in DSM, Control Panel > Terminal & SNMP > Enable SSH service.",
                "Your account is in the administrators group.",
                "Container Manager is installed (Package Center).",
            ]),
        NasType.Qnap => Make(type, KeyMethod.Simple,
            [
                "SSH is turned on: in QTS, Control Panel > Network & File Services > Telnet / SSH > Allow SSH connection.",
                "Your account is an administrator that may use SSH (Edit Access Permission on that page). The built-in admin account works.",
                "Container Station is installed (App Center).",
            ]),
        NasType.Unraid => Make(type, KeyMethod.PasteInUi,
            [
                "SSH is turned on: Settings > Management Access (it is by default).",
                "Docker is turned on: Settings > Docker.",
            ],
            pasteLocation: "Users > root > SSH authorized keys"),
        NasType.TrueNas => Make(type, KeyMethod.PasteInUi,
            [
                "SSH is running: System > Services > SSH, with Start Automatically ticked.",
                "You have an admin user (truenas_admin on a new install).",
                "TrueNAS SCALE is version 24.10 (Electric Eel) or later, so apps run on Docker.",
            ],
            SudoFallback.TellUserToAllowInUi,
            pasteLocation: "Credentials > Users > your user > Authorized Keys",
            sudoRefusedText: "In TrueNAS: Credentials > Users > your user > tick Allow all sudo commands with no password, then press Try again."),
        NasType.OpenMediaVault => Make(type, KeyMethod.RootOwned,
            [
                "SSH is turned on: Services > SSH.",
                "Your account is in the _ssh and sudo groups (Users).",
                "Docker is installed (the omv-extras compose plugin).",
            ]),
        NasType.Asustor => Make(type, KeyMethod.Simple,
            [
                "SSH is turned on: in ADM, Services > Terminal.",
                "You have the admin account's password (root uses the same one).",
                "Docker Engine is installed (App Central).",
            ]),
        NasType.TerraMaster => Make(type, KeyMethod.Simple,
            [
                "SSH is turned on: in TOS, Control Panel > Network Services > SSH.",
                "Your account is an administrator.",
                "Docker Manager is installed (TOS app center).",
            ],
            SudoFallback.SwitchToInstalled),
        NasType.Linux => Make(type, KeyMethod.RootOwned,
            [
                "The SSH server (sshd) is running.",
                "Your account may use sudo.",
                "Docker is installed.",
            ]),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    static SetupPlan Make(NasType type, KeyMethod key, IReadOnlyList<string> checklist,
        SudoFallback fallback = SudoFallback.None, string? pasteLocation = null, string sudoRefusedText = NoSudo)
    {
        var preset = NasPreset.For(type);
        var user = preset.ExampleDestination.Split('@')[0];
        // "you" in an example is a placeholder, not an account: leave the box empty.
        return new(type, key, preset.Mode == AgentMode.Installed, fallback, user == "you" ? "" : user,
            checklist, pasteLocation, sudoRefusedText);
    }
}
