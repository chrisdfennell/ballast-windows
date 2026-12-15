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
/// and the setup run read it, nothing here touches the network. <see cref="SshNotAllowedText"/>
/// is what the run says when the NAS takes no password over SSH for this account.
/// </summary>
public sealed record SetupPlan(
    NasType Nas,
    KeyMethod Key,
    bool InstallAgent,
    SudoFallback Fallback,
    string DefaultUser,
    IReadOnlyList<string> Checklist,
    string? PasteLocation,
    string SudoRefusedText,
    string SshNotAllowedText)
{
    const string NoSudo = "This account can't run admin commands (sudo). Use an administrator account.";
    const string NoPasswordSsh = "This NAS doesn't let this account sign in over SSH with a password. Allow it in the NAS's SSH settings, then sign in again.";

    public static SetupPlan For(NasType type) => type switch
    {
        NasType.Synology => Make(type, KeyMethod.RootOwned,
            [
                "SSH is turned on: in DSM, Control Panel > Terminal & SNMP > Enable SSH service.",
                "Your account is in the administrators group.",
                "Container Manager is installed (Package Center).",
            ],
            sshNotAllowedText: "DSM doesn't take a password over SSH for this account. Sign in with an account in the administrators group, and check Control Panel > Terminal & SNMP > Enable SSH service."),
        NasType.Qnap => Make(type, KeyMethod.Simple,
            [
                "SSH is turned on: in QTS, Control Panel > Network & File Services > Telnet / SSH.",
                "Your administrator account may use SSH (Edit Access Permission on that page).",
                "Container Station is installed (App Center).",
            ],
            sshNotAllowedText: "This account may not use SSH on this NAS. In QTS: Control Panel > Network & File Services > Telnet / SSH > Edit Access Permission, allow it, then sign in again."),
        NasType.Unraid => Make(type, KeyMethod.PasteInUi,
            [
                "SSH is turned on: Settings > Management Access (it is by default).",
                "Docker is turned on: Settings > Docker.",
            ],
            pasteLocation: "Users > root > SSH authorized keys",
            sshNotAllowedText: "Unraid only lets root sign in over SSH. Sign in as root, with root's password."),
        NasType.TrueNas => Make(type, KeyMethod.PasteInUi,
            [
                "SSH is running: System > Services > SSH, with Start Automatically and Allow Password Authentication turned on.",
                "You have an admin user (truenas_admin on a new install) with SSH password login turned on (Credentials > Users).",
                "TrueNAS SCALE is version 24.10 (Electric Eel) or later, so apps run on Docker.",
            ],
            SudoFallback.TellUserToAllowInUi,
            pasteLocation: "Credentials > Users > your user > Authorized Keys",
            sudoRefusedText: "In TrueNAS: Credentials > Users > your user > turn on Allow all sudo commands with no password, then press Try again.",
            sshNotAllowedText: "TrueNAS only takes a key over SSH for this account. For setup, allow a password: System > Services > SSH > Allow Password Authentication, and Credentials > Users > your user > SSH password login. Then sign in again."),
        NasType.OpenMediaVault => Make(type, KeyMethod.RootOwned,
            [
                "SSH is turned on: Services > SSH.",
                "Your account is in the _ssh and sudo groups (Users).",
                "Docker is installed (the omv-extras compose plugin).",
            ],
            sshNotAllowedText: "This account may not use SSH on this NAS. In openmediavault, add it to the _ssh group (Users), and check that Services > SSH allows password sign-in. Then sign in again."),
        NasType.Asustor => Make(type, KeyMethod.Simple,
            [
                "SSH is turned on: in ADM, Services > Terminal.",
                "You have the admin account's password (root uses the same one).",
                "Docker Engine is installed (App Central).",
            ],
            sshNotAllowedText: "ADM only lets admin and root sign in over SSH. Sign in as admin, and check that Services > Terminal is turned on."),
        NasType.TerraMaster => Make(type, KeyMethod.Simple,
            [
                "SSH is turned on: in TOS, Control Panel > Network Services > SSH.",
                "Your account is an administrator.",
                "Docker Manager is installed (TOS app center).",
            ],
            SudoFallback.SwitchToInstalled,
            sshNotAllowedText: "TOS doesn't take a password over SSH for this account. Sign in with an administrator account, and check Control Panel > Network Services > SSH."),
        NasType.Linux => Make(type, KeyMethod.RootOwned,
            [
                "The SSH server (sshd) is running.",
                "Your account may use sudo.",
                "Docker is installed.",
            ],
            sshNotAllowedText: "The SSH server doesn't take a password for this account. For setup, set PasswordAuthentication yes in /etc/ssh/sshd_config and restart sshd, then sign in again."),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    static SetupPlan Make(NasType type, KeyMethod key, IReadOnlyList<string> checklist,
        SudoFallback fallback = SudoFallback.None, string? pasteLocation = null, string sudoRefusedText = NoSudo,
        string sshNotAllowedText = NoPasswordSsh)
    {
        var preset = NasPreset.For(type);
        var user = preset.ExampleDestination.Split('@')[0];
        // "you" in an example is a placeholder, not an account: leave the box empty.
        return new(type, key, preset.Mode == AgentMode.Installed, fallback, user == "you" ? "" : user,
            checklist, pasteLocation, sudoRefusedText, sshNotAllowedText);
    }
}
