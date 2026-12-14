# Ballast for Windows

[![Build](https://github.com/chrisdfennell/ballast-windows/actions/workflows/build.yml/badge.svg)](https://github.com/chrisdfennell/ballast-windows/actions/workflows/build.yml)

Docker containers on your NAS, from the Windows system tray: what's running, what's healthy, what stopped, which images have updates, and one-click start, stop, restart and "open web UI".

This is a Windows port of [Ballast](https://github.com/bryanmanio/ballast), the macOS menu bar app by Bryan Manio. It keeps the original's design: nothing runs on your PC but a tray app, and nothing runs on the NAS but a short POSIX shell script that Docker answers through, reached over your own SSH key. Like the original it is free software under the GNU GPL, version 3 (see `LICENSE`).

## Screenshots

<p>
  <img src="https://raw.githubusercontent.com/chrisdfennell/ballast-windows/screenshots/popup.png" alt="The Ballast popup in light mode, listing containers grouped by project" width="300">
  <img src="https://raw.githubusercontent.com/chrisdfennell/ballast-windows/screenshots/popup-dark.png" alt="The same popup in dark mode" width="300">
</p>
<p>
  <img src="https://raw.githubusercontent.com/chrisdfennell/ballast-windows/screenshots/settings-1.png" alt="Settings: NAS type, setup steps and SSH destination" width="420">
  <img src="https://raw.githubusercontent.com/chrisdfennell/ballast-windows/screenshots/history.png" alt="History: crashes, restarts, stops and updates per container" width="520">
</p>

These are taken from the demo data by the build on Windows. To refresh them after changing the UI, run the Build workflow by hand from the Actions tab.

## Download

From the [latest release](https://github.com/chrisdfennell/ballast-windows/releases/latest), take either:

- **`Ballast-Setup-<version>-x64.exe`**: the installer. It installs for your Windows account only (no admin prompt), into `%LOCALAPPDATA%\Programs\Ballast`, adds Start menu shortcuts for Ballast and its demo, and has a normal uninstaller under Settings > Apps. Running a newer installer upgrades in place and keeps your settings.
- **`Ballast-<version>-x64.exe`**: the same app as one file. Nothing to install and no .NET needed; put it anywhere and run it.

`SHA256SUMS.txt` lists the checksums of both.

Windows SmartScreen may warn the first time, since the files aren't code-signed: choose *More info* > *Run anyway*.

## What's in the repo

| Path | What it is |
|---|---|
| `nas\deploy-key.ps1` | Sets up SSH key sign-in to the NAS (asks for the NAS password once or twice). |
| `nas\deploy.ps1` | Installs the agent on the NAS with a narrow sudo rule. Only for "Installed" mode. |
| `nas\ballast-agent` | The script that runs on the NAS. Ballast also carries a copy inside the .exe. |
| `nas\install.sh`, `nas\install-key.sh` | Run on the NAS by the two .ps1 scripts. |
| `src\` | Source: `Ballast.Core` (everything but the UI, cross-platform) and `Ballast.Windows` (the tray app). |
| `tests\` | Unit tests for the core, including running the real agent script against a fake Docker. |
| `installer\Ballast.iss` | The Inno Setup script for the installer. |
| `.github\workflows\build.yml` | The automatic build (see Building). |

## Try it first without a NAS

    Ballast.exe --demo

Demo mode shows ten sample containers with every status (healthy, unhealthy, restarting, stopped, image updates) and keeps its settings separate from the real ones.

## Set up

1. Windows 10 (1809 or later) and 11 include the OpenSSH client. If `ssh` isn't found in PowerShell, add it under Settings > System > Optional features > OpenSSH Client.
2. Run `Ballast.exe`. The Settings window opens. Pick your NAS type: Ballast fills in the right options and shows the steps for that NAS.
3. Follow those steps, enter the SSH destination (for example `admin@qnap.local`), and press **Test connection**.
4. Save. Ballast lives in the tray (you may need to drag its icon out of the ^ overflow area). Click it, or press **Ctrl+Alt+B**.

If PowerShell refuses to run the scripts, run them as `powershell -ExecutionPolicy Bypass -File .\nas\deploy-key.ps1 ...`, or right-click each .ps1 > Properties > Unblock first.

### Two ways to run the agent

- **Send the script with each call (Inline)**: Ballast pipes the agent over SSH every refresh and runs it with `sh -s`. Nothing is installed on the NAS, so there is nothing for a reboot or firmware update to wipe. This is the default for QNAP, Unraid, TrueNAS SCALE, Asustor and TerraMaster.
- **Installed on the NAS**: `deploy.ps1` puts the agent in `/usr/local/bin` and adds a sudoers rule that lets your account run that one script, and nothing else, as root. This is how the Mac version works and the default for Synology, OpenMediaVault and other Linux servers.

**Use sudo** decides whether the agent runs through `sudo -n`. Turn it off when you sign in as root (QNAP's `admin`, Unraid's `root`) or as a user in the `docker` group.

### Per NAS

**QNAP (QTS / QuTS hero)**
- Control Panel > Network & File Services > Telnet / SSH: tick *Allow SSH connection*; under *Edit Access Permission*, allow the account.
- Container Station must be installed. The agent finds its `docker` through QNAP's own package registry (`getcfg container-station Install_Path`), so it works whichever volume Container Station lives on.
- `.\nas\deploy-key.ps1 admin@qnap.local -Simple` adds your key. On QNAP it's also written to `/etc/config/ssh/authorized_keys`, the part of the system QNAP keeps across reboots.
- Settings: QNAP, Inline, Use sudo off.

**Synology (DSM 7)**
- Control Panel > Terminal & SNMP: enable SSH. Use an administrators-group account. Container Manager must be installed.
- `.\nas\deploy-key.ps1 you@diskstation.local`, then `.\nas\deploy.ps1 you@diskstation.local`.
- Settings: Synology, Installed, Use sudo on. (Inline with sudo also works, but needs a sudo rule anyway, so Installed is simpler.)

**Unraid**
- Add your public key under Users > root > SSH authorized keys. Run `ssh root@tower.local` once in PowerShell and answer yes, so Windows trusts it.
- Settings: Unraid, Inline, Use sudo off.

**TrueNAS SCALE 24.10 or later** (earlier releases ran apps on Kubernetes, not Docker)
- Start the SSH service. Give your admin user your public key and either *Allow all sudo commands with no password*, or put it in the `docker` group and turn Use sudo off.
- Settings: TrueNAS SCALE, Inline.

**OpenMediaVault, other Linux servers**: Installed mode with `deploy-key.ps1` and `deploy.ps1`, as for Synology; or Inline with Use sudo off if your account is in the `docker` group.

**Asustor, TerraMaster**: Inline. Sign in as an account that can run Docker (root, or sudo with a rule).

### Remote access

*Remote hostname* (for example a Tailscale name) is used for web links when the LAN name doesn't answer. As on the Mac, the SSH destination itself is used as given, so if you're away from home it needs to resolve too (a Host entry in `%USERPROFILE%\.ssh\config` with your Tailscale name works).

## Using it

- **Left-click** the tray icon (or Ctrl+Alt+B) to open the list. **Right-click** the icon for Refresh, History, Settings and Quit.
- Hover a row for **Open** and **Restart** (or **Start**) buttons. Click a row to open its web UI; right-click a row for everything else: other ports, copy URL, stop, open the image on Docker Hub or GitHub, copy the `docker compose pull && up -d` command, hide, mute.
- Keys: Ctrl+F filter, Ctrl+R or F5 refresh, Ctrl+1 / Ctrl+2 or Ctrl+Tab for Running / Stopped, Up/Down and Enter, the Menu key for the row menu, Ctrl+Y history, Ctrl+, settings, Esc close.
- The tray icon gets an amber or red dot when something that should be running isn't healthy.

### Container labels

Same as the Mac version: `ballast.url`, `ballast.port`, `ballast.scheme`, `ballast.path`, `ballast.name`, `ballast.group`, `ballast.hide=true`, `ballast.notify=false`, `ballast.updates=false`, `ballast.probe=false`.

## What's different from the Mac version

- Tray icon and popup window instead of a menu bar item and popover; balloon notifications instead of macOS notifications; Ctrl+Alt+B instead of ⌥⌘B.
- Works with more than Synology: the agent finds Docker on QNAP, Asustor, Unraid, TrueNAS SCALE, OpenMediaVault and plain Linux, and the new Inline mode needs nothing installed, for systems that wipe `/usr/local/bin` at reboot.
- Windows' OpenSSH can't share one connection between commands, so every refresh opens a new SSH connection. It's quick on a LAN; if you notice it on a slow link, raise the refresh interval.
- The deploy scripts are PowerShell, and ask for the NAS password more than once for the same reason.
- No in-app check for new versions yet; new versions are published as GitHub releases.
- Optional *Start Ballast when I sign in to Windows* setting (off by default).

## Privacy

Ballast stores no passwords; it uses your SSH key. Settings and history are in `%APPDATA%\Ballast`. The only traffic beyond your network is the image-update check, which asks the image's registry (Docker Hub, GHCR, lscr.io and so on) for the current digest; turn it off under Settings > General.

## Building

Every push and pull request runs the [Build](.github/workflows/build.yml) workflow on GitHub:

1. On Linux: checks the NAS scripts with `sh -n` and runs the unit tests, which run the real agent script against a fake Docker.
2. On Windows: checks that the PowerShell setup scripts parse in Windows PowerShell 5.1, builds the single-file `Ballast.exe`, starts it with `--smoke-test` (demo data; it opens the popup, every Settings tab and History, then quits), builds the installer with Inno Setup, then installs and uninstalls it silently.
3. The exe, the installer and the checksums are kept with each run under *Actions*.

Screenshots are only taken when you start a build by hand (*Actions* > *Build* > *Run workflow*) or push a release tag. That run also saves each window in light and dark mode and puts the pictures on the `screenshots` branch, which the README shows.

To publish a release, push a version tag; the same checks run, then a GitHub release is created with the files:

    git tag v1.0.1
    git push origin v1.0.1

To build on your own machine with the .NET 8 SDK:

    dotnet test tests/Ballast.Core.Tests
    dotnet publish src/Ballast.Windows -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish

and, for the installer, with [Inno Setup 6](https://jrsoftware.org/isinfo.php):

    iscc /DAppVersion=1.0.1 installer\Ballast.iss

`Ballast.exe --smoke-test --screenshots <folder>` runs the same self-check locally.

## Licence and credit

Ballast is © Bryan Manio and contributors, licensed under the GNU General Public License v3.0. This port is a derivative work under the same licence: the NAS scripts are the original's with the changes marked at the top of `ballast-agent`, and the C# code is a translation of the original Swift. See `NOTICE`.
