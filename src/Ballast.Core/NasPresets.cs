// Ballast for Windows — GPL-3.0. New in the Windows port.

namespace Ballast.Core;

public enum NasType { Synology, Qnap, Unraid, TrueNas, OpenMediaVault, Asustor, TerraMaster, Linux }

/// <summary>
/// What each kind of NAS needs. The original only targeted Synology DSM, where
/// /usr/local/bin and /etc/sudoers.d survive a reboot. QNAP and Unraid rebuild
/// their root filesystem at every boot and TrueNAS SCALE keeps /usr read-only,
/// so for those the agent is piped over SSH with each call (Inline) instead.
/// </summary>
public sealed record NasPreset(
    NasType Type,
    string Name,
    AgentMode Mode,
    bool UseSudo,
    string ExampleDestination,
    string Summary,
    IReadOnlyList<string> Steps)
{
    public static readonly IReadOnlyList<NasPreset> All =
    [
        new(NasType.Synology, "Synology (DSM 7)", AgentMode.Installed, true, "you@diskstation.local",
            "Installs a small script on the NAS and lets your account run only that script as root.",
            [
                "In DSM: Control Panel > Terminal & SNMP > tick Enable SSH service.",
                "Use an account in the administrators group. Container Manager must be installed.",
                "In PowerShell, from the Ballast folder: .\\nas\\deploy-key.ps1 you@diskstation.local (sets up key sign-in, asks for your password once).",
                "Then: .\\nas\\deploy.ps1 you@diskstation.local (installs the agent and its sudo rule).",
                "Back here, press Test connection.",
            ]),
        new(NasType.Qnap, "QNAP (QTS / QuTS hero)", AgentMode.Inline, false, "admin@qnap.local",
            "Nothing is installed on the NAS: Ballast sends its script with each call. QNAP resets /usr/local/bin and sudo rules at every reboot, so this is the setup that keeps working.",
            [
                "In QTS: Control Panel > Network & File Services > Telnet / SSH > tick Allow SSH connection. Under Edit Access Permission, allow the account you'll use.",
                "Use the built-in admin account (or another administrator QTS allows SSH for). Container Station must be installed.",
                "In PowerShell, from the Ballast folder: .\\nas\\deploy-key.ps1 admin@qnap.local -Simple (adds your key to the account, asks for the password once).",
                "If QTS shows its text menu when you sign in, Ballast still works: it runs commands directly and never opens that menu.",
                "Back here, press Test connection.",
            ]),
        new(NasType.Unraid, "Unraid", AgentMode.Inline, false, "root@tower.local",
            "Nothing is installed: Unraid runs from RAM and forgets files outside /boot and the array at reboot.",
            [
                "Settings > Management Access: SSH must be enabled (it is by default).",
                "Add your public key to root under Users > root > SSH authorized keys (Unraid 6.10 and later keeps it across reboots).",
                "Your key is in %USERPROFILE%\\.ssh\\id_ed25519.pub. Run ssh-keygen -t ed25519 in PowerShell first if you have none, and leave the passphrase empty.",
                "Run ssh root@tower.local once in PowerShell and answer yes, so Windows trusts the server.",
                "Back here, press Test connection.",
            ]),
        new(NasType.TrueNas, "TrueNAS SCALE", AgentMode.Inline, true, "truenas_admin@truenas.local",
            "Nothing is installed: /usr is read-only on SCALE. Apps run on Docker from 24.10 (Electric Eel) onward.",
            [
                "System > Services > SSH: start it and tick Start Automatically.",
                "Credentials > Users > your admin user: paste your public key, and either tick Allow all sudo commands with no password, or add the user to the docker group and untick Use sudo below.",
                "Run ssh truenas_admin@truenas.local once in PowerShell and answer yes, so Windows trusts the server.",
                "Ballast lists every Docker container, including those TrueNAS Apps created (their names start with ix-).",
                "Back here, press Test connection.",
            ]),
        new(NasType.OpenMediaVault, "OpenMediaVault", AgentMode.Installed, true, "you@openmediavault.local",
            "A normal Debian system, so the Synology-style install works and survives reboots. Inline also works if you'd rather install nothing.",
            [
                "Services > SSH: enable it, and add your account to the _ssh group under Users.",
                "Install Docker through the omv-extras compose plugin.",
                "In PowerShell: .\\nas\\deploy-key.ps1 you@openmediavault.local, then .\\nas\\deploy.ps1 you@openmediavault.local",
                "Back here, press Test connection.",
            ]),
        new(NasType.Asustor, "Asustor (ADM)", AgentMode.Inline, false, "admin@asustor.local",
            "Nothing is installed. Uses the Docker Engine app from App Central.",
            [
                "Services > Terminal: enable SSH. Sign in as admin (or root, with the admin password).",
                "Install Docker Engine (docker-ce) from App Central.",
                "In PowerShell: .\\nas\\deploy-key.ps1 admin@asustor.local -Simple",
                "Back here, press Test connection.",
            ]),
        new(NasType.TerraMaster, "TerraMaster (TOS)", AgentMode.Inline, true, "you@terramaster.local",
            "Nothing is installed. Uses Docker Manager from the TOS app center.",
            [
                "Control Panel > Network Services > SSH: enable it.",
                "Use an administrator account; sudo is needed for Docker unless you sign in as root.",
                "In PowerShell: .\\nas\\deploy-key.ps1 you@terramaster.local -Simple",
                "If Test connection says sudo needs a password, run .\\nas\\deploy.ps1 once to add the sudo rule, or switch to the root account and untick Use sudo.",
            ]),
        new(NasType.Linux, "Other Linux server", AgentMode.Installed, true, "you@server.local",
            "Any Linux box with Docker. Installed mode puts the agent in /usr/local/bin with a sudo rule; if your account is in the docker group you can pick Inline and untick Use sudo instead.",
            [
                "Make sure sshd is running and Docker is installed.",
                "In PowerShell: .\\nas\\deploy-key.ps1 you@server.local, then .\\nas\\deploy.ps1 you@server.local",
                "Or, with your account in the docker group: Inline mode, Use sudo off, nothing to install.",
                "Back here, press Test connection.",
            ]),
    ];

    public static NasPreset For(NasType type) => All.First(p => p.Type == type);

    public void ApplyTo(AppSettings settings)
    {
        settings.NasType = Type;
        settings.AgentMode = Mode;
        settings.UseSudo = UseSudo;
    }
}
