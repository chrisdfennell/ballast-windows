<p align="center">
  <img src="docs/images/ballast.png" alt="" width="88">
</p>

<h1 align="center">Ballast for Windows</h1>

<p align="center"><a href="https://github.com/chrisdfennell/ballast-windows/releases"><img src="https://chrisdfennell.github.io/img/badges/repo/ballast-windows.svg" alt="Downloads, newest release, stars and license"></a></p>

<p align="center">
  <a href="https://github.com/chrisdfennell/ballast-windows/actions/workflows/build.yml"><img src="https://github.com/chrisdfennell/ballast-windows/actions/workflows/build.yml/badge.svg" alt="Build"></a>
  <img src="https://chrisdfennell.github.io/img/badges/made/windows-10-11.svg" alt="Windows 10 and 11">
  <img src="https://chrisdfennell.github.io/img/badges/made/net-8.svg" alt=".NET 8">
</p>

<p align="center">
  <a href="https://getballast.win/"><b>getballast.win</b></a> &nbsp;·&nbsp;
  <a href="#download"><b>Download</b></a> &nbsp;·&nbsp;
  <a href="#set-up"><b>Set up</b></a> &nbsp;·&nbsp;
  <a href="#try-it-first-without-a-nas"><b>Try the demo</b></a> &nbsp;·&nbsp;
  <a href="#using-it"><b>Using it</b></a> &nbsp;·&nbsp;
  <a href="https://github.com/bryanmanio/ballast">The Mac original</a>
</p>

<p align="center">
  <a href="https://github.com/chrisdfennell/ballast-windows/releases/latest"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/images/hero-dark.png"><img src="docs/images/hero.png" alt="Every container on your NAS, one click from the taskbar. The Ballast popup open above the Windows taskbar, listing containers by project with their status" width="100%"></picture></a>
</p>

Ballast is a Windows port of [Ballast](https://github.com/bryanmanio/ballast), the macOS menu bar app by Bryan Manio. It keeps the original's design: nothing runs on your PC but a tray app, and nothing runs on the NAS but a short POSIX shell script that Docker answers through, reached over your own SSH key. Like the original it is free software under the GNU GPL, version 3 (see `LICENSE`).

**At a glance**

- **Every container at a glance**, grouped by Compose project, with health, uptime and the ports it publishes.
- **One click** to open a container's web UI, or to start, stop and restart it. Right-click a project's header to restart, stop or start all of its containers shown in the list.
- **Logs** for any container, running or stopped: the last 500 lines, with a filter and Follow.
- **A shell in any running container**, in Windows Terminal, over your own SSH key.
- **CPU and memory** of each running container in the list, and a **warning when a disk on the NAS is nearly full**.
- **Image updates** flagged per container, with the `docker compose pull && up -d` line ready to copy.
- **History** of crashes, restarts, stops and updates, and a tray dot that turns amber or red when something isn't healthy.
- **A Windows notification when a container crashes**, with **Restart** and **Logs** buttons on it.
- **Works with most NAS brands**: Synology, QNAP, Unraid, TrueNAS SCALE, OpenMediaVault, Asustor, TerraMaster and plain Linux.
- **More than one NAS** in the same list, a section each, with one tray dot for all of them.
- **Home Assistant**, if you want it: Ballast can send your containers' state to a webhook, for a sensor and your own automations. Off by default.
- **A setup wizard** that does the SSH key, the agent and the checks for you. Your NAS password is used once and never saved.
- **Tells you when a new Ballast is out**: it asks GitHub once a day and puts a download link in the popup and the tray menu.

## Screenshots

<table>
  <tr>
    <td align="center" colspan="2"><b>Setting up</b>: pick your NAS, check a few things, sign in once</td>
  </tr>
  <tr>
    <td align="center"><picture><source media="(prefers-color-scheme: dark)" srcset="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/setup-2-dark.png"><img src="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/setup-2.png" alt="Setup wizard: pick which NAS you have" width="400"></picture></td>
    <td align="center"><picture><source media="(prefers-color-scheme: dark)" srcset="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/setup-3-dark.png"><img src="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/setup-3.png" alt="Setup wizard: a short checklist of what to turn on on the NAS" width="400"></picture></td>
  </tr>
  <tr>
    <td align="center"><picture><source media="(prefers-color-scheme: dark)" srcset="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/setup-6-dark.png"><img src="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/setup-6.png" alt="Setup wizard: each setup step checked off as it finishes" width="400"></picture></td>
    <td align="center"><picture><source media="(prefers-color-scheme: dark)" srcset="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/setup-7-dark.png"><img src="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/setup-7.png" alt="Setup wizard: connected, with the Docker version and the number of containers" width="400"></picture></td>
  </tr>
  <tr>
    <td align="center" colspan="2"><b>Day to day</b>: what happened, and where to change things</td>
  </tr>
  <tr>
    <td align="center"><picture><source media="(prefers-color-scheme: dark)" srcset="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/history-dark.png"><img src="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/history.png" alt="History: crashes, restarts, stops and updates per container" width="400"></picture></td>
    <td align="center"><picture><source media="(prefers-color-scheme: dark)" srcset="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/settings-1-dark.png"><img src="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/settings-1.png" alt="Settings, Connection tab: the connection status, Run setup again, and the advanced options folded away" width="400"></picture></td>
  </tr>
</table>

<sub>Taken from the demo data by the build on Windows, in light and dark mode: GitHub shows the ones that match your theme. To refresh them after changing the UI, run the Build workflow by hand from the Actions tab.</sub>

## Download

From the [latest release](https://github.com/chrisdfennell/ballast-windows/releases/latest), take either:

- **`Ballast-Setup-<version>-x64.exe`**: the installer. It installs for your Windows account only (no admin prompt), into `%LOCALAPPDATA%\Programs\Ballast`, adds Start menu shortcuts for Ballast and its demo, and has a normal uninstaller under Settings > Apps, which also clears Ballast's notifications. Running a newer installer upgrades in place and keeps your settings.
- **`Ballast-<version>-x64.exe`**: the same app as one file. Nothing to install and no .NET needed; put it anywhere and run it. Its notifications leave a little behind in your Windows account: their registration under `HKEY_CURRENT_USER` and an icon in `%LOCALAPPDATA%\ToastNotificationManagerCompat`. Before you delete the file, run `Ballast.exe --cleanup-notifications` (with the file's own name) to remove them.

`SHA256SUMS.txt` lists the checksums of both.

Windows SmartScreen may warn the first time, since the files aren't code-signed: choose *More info* > *Run anyway*.

## What's in the repo

| Path | What it is |
|---|---|
| `nas\deploy-key.ps1` | Sets up SSH key sign-in to the NAS from the command line (the setup wizard does the same in the app). |
| `nas\deploy.ps1` | Installs the agent on the NAS with a narrow sudo rule. Only for "Installed" mode. |
| `nas\ballast-agent` | The script that runs on the NAS. Ballast also carries a copy inside the .exe. |
| `nas\install.sh`, `nas\install-key.sh` | Run on the NAS by the two .ps1 scripts. |
| `src\` | Source: `Ballast.Core` (everything but the UI, cross-platform) and `Ballast.Windows` (the tray app). |
| `tests\` | Unit tests for the core, including running the real agent script against a fake Docker. |
| `installer\Ballast.iss` | The Inno Setup script for the installer. |
| `.github\workflows\build.yml` | The automatic build (see Building). |

## Try it first without a NAS

    Ballast.exe --demo

Demo mode shows ten sample containers with every status (healthy, unhealthy, restarting, stopped, image updates) and keeps its settings separate from the real ones. `Ballast.exe --demo --two` adds a second demo NAS, `backup-nas`, to show the list with more than one NAS.

## Set up

Run `Ballast.exe`. The first time, the setup wizard opens:

<p align="center">
  <picture><source media="(prefers-color-scheme: dark)" srcset="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/setup-4-dark.png"><img src="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/setup-4.png" alt="Setup wizard: sign in with the NAS address, user name and password" width="420"></picture>
</p>

1. **Which NAS?** Pick yours: Synology, QNAP, Unraid, TrueNAS SCALE, OpenMediaVault, Asustor, TerraMaster or another Linux server.
2. **Get it ready.** A short checklist of what to turn on on the NAS (SSH, an account that may use it, the NAS's Docker app). If it's already done, press Next.
3. **Sign in** with the NAS address, user name and password. The password is used once, to set things up, and never saved.
   Already sign in to it with an SSH key, maybe with password sign-in turned off? Turn on *I can already sign in to it with an SSH key* and give the *SSH destination* instead: `user@host`, or a `Host` name from `%USERPROFILE%\.ssh\config`, with *Address for links* (its LAN name or IP) when it's a config name. No password is asked for. Setup skips the fingerprint, key and agent steps and only checks that Docker answers over your own key and SSH config, so the server has to be known to this PC already (sign in once with `ssh` in a terminal). Ballast then sends its script with each refresh (Inline) and tries Docker without sudo first, then with `sudo -n`. To have the agent installed on the server, use the password setup.
4. **Is this your NAS?** The first time this PC connects, Ballast shows the NAS's fingerprint and asks before trusting it. If that NAS's key ever changes, setup stops and says so.
5. **Setting up.** Ballast makes its own SSH key (`%USERPROFILE%\.ssh\id_ballast`), adds it to the NAS, installs the agent where that NAS needs it, and checks that Docker answers over the new key. If a step fails, it says what went wrong in plain words, with *Try again*.
6. **Done.** Ballast lives in the tray (you may need to drag its icon out of the ^ overflow area). Click it, or press **Ctrl+Alt+B**.

Run it again any time from the tray menu (*Set up…*) or *Settings > Connection > Run setup again…*. Everything it sets is also under *Advanced* on that tab.

Windows 10 (1809 or later) and 11 include the OpenSSH client that Ballast uses for every refresh. If the wizard says `ssh` isn't there, add it under *Settings > System > Optional features > OpenSSH Client*.

### Prefer the command line?

The scripts in `nas\` do the same as the wizard: `.\nas\deploy-key.ps1 <user>@<nas>` sets up key sign-in (add `-Simple` on QNAP, Asustor and TerraMaster), and `.\nas\deploy.ps1 <user>@<nas>` installs the agent for Installed mode. Then enter the SSH destination under *Settings > Connection > Advanced* and press **Test connection**. If PowerShell refuses to run them, use `powershell -ExecutionPolicy Bypass -File .\nas\deploy-key.ps1 ...`, or right-click each .ps1 > Properties > Unblock first.

### Two ways to run the agent

- **Send the script with each call (Inline)**: Ballast pipes the agent over SSH every refresh and runs it with `sh -s`. Nothing is installed on the NAS, so there is nothing for a reboot or firmware update to wipe. This is the default for QNAP, Unraid, TrueNAS SCALE, Asustor and TerraMaster.
- **Installed on the NAS**: `deploy.ps1` puts the agent in `/usr/local/bin` and adds a sudoers rule that lets your account run that one script, and nothing else, as root. This is how the Mac version works and the default for Synology, OpenMediaVault and other Linux servers.

**Use sudo** decides whether the agent runs through `sudo -n`. Turn it off when you sign in as root (QNAP's `admin`, Unraid's `root`) or as a user in the `docker` group.

### Per NAS

What the wizard does differently for each NAS, and what it can't do for you:

- **QNAP (QTS / QuTS hero)**: Inline, no sudo. The key also goes into QNAP's own key file under `/etc/config`, the part of the system QNAP keeps across reboots. The agent finds Container Station's `docker` through QNAP's own package registry, whichever volume it lives on. QTS's text menu at sign-in doesn't get in the way: Ballast runs commands directly.
- **Synology (DSM 7)**: Installed, with a sudo rule for that one script. The wizard installs both, using your password once for sudo.
- **Unraid**: Inline, as root. Unraid only keeps keys you paste into its own settings, so the wizard shows the key with a *Copy* button and waits while you paste it under *Users > root > SSH authorized keys*.
- **TrueNAS SCALE 24.10 or later** (earlier releases ran apps on Kubernetes, not Docker): Inline with sudo. Paste the key the wizard shows under *Credentials > Users > your user > Authorized Keys*. If sudo asks for a password, turn on *Allow all sudo commands with no password* for that user and press *Try again*, or put the user in the `docker` group and turn *Use sudo* off under *Advanced*.
- **OpenMediaVault, other Linux servers**: Installed, as on Synology. Inline with *Use sudo* off also works if your account is in the `docker` group.
- **Asustor**: Inline. **TerraMaster**: Inline; if sudo asks for a password, the wizard switches to Installed and adds the sudo rule itself.

### Remote access

*Remote hostname* (for example a Tailscale name) is used for web links when the LAN name doesn't answer. As on the Mac, the SSH destination itself is used as given, so if you're away from home it needs to resolve too (a Host entry in `%USERPROFILE%\.ssh\config` with your Tailscale name works).

## Using it

- **Left-click** the tray icon (or Ctrl+Alt+B) to open the list. **Right-click** the icon for Refresh, History, Settings, *Set up…* (runs the setup wizard again, for the first NAS if you have several) and Quit, plus *Download Ballast x.y.z…* when a new version is out.
- Hover a row for **Open** and **Restart** (or **Start**) buttons. Click a row to open its web UI; right-click a row for everything else: other ports, copy URL, logs, a shell, stop, open the image on Docker Hub or GitHub, copy the `docker compose pull && up -d` command, hide, mute.
- Keys: Ctrl+F filter, Ctrl+R or F5 refresh, Ctrl+1 / Ctrl+2 or Ctrl+Tab for Running / Stopped, Up/Down and Enter, the Menu key for the row menu, Ctrl+L logs for the selected row (from the filter box, the first match), Ctrl+Y history, Ctrl+, settings, Esc close.
- **Logs** (row menu or Ctrl+L) opens a window with the container's last 500 lines, newest at the bottom, in your local time. Type in the filter (Ctrl+F) to show only matching lines, tick **Follow** to read it again every 3 seconds while the window is open, and **Copy** copies the lines shown. With an agent installed on the NAS (Installed mode) from before Ballast 1.2, the window asks you to run *Set up…* again to update it.
- **Open a shell** (row menu, running containers) opens a new Windows Terminal tab (or, if Windows Terminal isn't installed, an ssh window that stays open after an error so you can read it) with `docker exec -it` into the container, bash if it has it, otherwise sh. It is your own SSH session with your own key, not the agent: when Ballast uses sudo, sudo may ask for your password there.
- **Right-click a project's header** (shown when containers are grouped by Compose project) for *Restart all* and *Stop all…* on the Running tab, or *Start all* on the Stopped tab. They act on that project's containers shown under the header, so a filter you typed narrows them too, and hidden containers are never touched. The containers go one after another, each row showing its progress, and anything that failed is listed in one message at the end.
- The tray icon gets an amber or red dot when something that should be running isn't healthy.
- While the list is open, each running container shows its CPU and memory use on the right of its second line (`3% · 412 MB`), read with each refresh. Nothing shows there when the agent can't say, for example an agent installed on the NAS (Installed mode) from before Ballast 1.3: run *Set up…* again to update it.
- About every 15 minutes, with a refresh, Ballast checks how full the NAS's disks are: the ones Docker keeps its data on and the ones holding folders mounted into containers. A disk at or over the warning level (90% unless you change it under *Settings > General*) gets a line at the top of the list (`/share/CACHEDEV1_DATA is 93% full, 120 GB free`) and one Windows notification. It notifies again only after that disk has dropped 5 points below the level and filled up again.
- When a container stops unexpectedly, a Windows notification says which one and why. **Restart** and **Logs** on the notification act on that container; clicking the notification itself opens the list. Several at once share one notification with *Open Ballast*, and the one for a new version of Ballast has **Download**. Turn them off under *Settings > General*, or for one container with *Don't notify me about this one* in its row menu.

### Container labels

Same as the Mac version: `ballast.url`, `ballast.port`, `ballast.scheme`, `ballast.path`, `ballast.name`, `ballast.group`, `ballast.hide=true`, `ballast.notify=false`, `ballast.updates=false`, `ballast.probe=false`.

## More than one NAS

Ballast can watch several NASes at once. *Settings > Connection > Add a NAS…* runs the setup wizard for a new one; the NASes you have stay as they are. A server you already sign in to with an SSH key, such as a Linux VM with password sign-in turned off, needs no password: turn on *I can already sign in to it with an SSH key* on the wizard's *Sign in* page (see [Set up](#set-up)).

<p align="center">
  <picture><source media="(prefers-color-scheme: dark)" srcset="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/popup-two-nas-dark.png"><img src="https://github.com/chrisdfennell/ballast-windows/raw/screenshots/popup-two-nas.png" alt="The Ballast popup with two NASes: each NAS's name above its own Compose projects" width="380"></picture>
</p>

- The list has a section per NAS, headed by its name, with its Compose projects under it. The filter, the Running and Stopped tabs and the counts at the top cover all of them. With one NAS the list looks as it always has.
- A NAS that can't be reached says why in its own section, in place of its containers. The others carry on as before: their rows, their notifications and the tray dot. The dot shows the worst state of the NASes that answer, so one that can't be reached doesn't change it; that NAS shows in its section and in the tray icon's tooltip, which has a line per NAS. Only when no NAS answers does the dot turn gray, as it does for a single NAS.
- Everything on a row works on that row's NAS: logs, a shell, start, stop and restart, the project menu, hide and mute. Notifications name the NAS, and their **Restart** and **Logs** buttons act on the container on that NAS. The disk warning says which NAS's disk is nearly full.
- History has a NAS column.
- *Settings > Connection* lists the NASes. Pick one to give it a *Name*, run setup for it again, or change its *Advanced* fields. *Remove…* takes it off the list after asking: nothing on the NAS changes, and its history file stays in `%APPDATA%\Ballast`.

## Home Assistant

Ballast can tell [Home Assistant](https://www.home-assistant.io/) how your containers are doing, so you can show it on a dashboard or act on it in an automation. It's **off by default**. When you turn it on, Ballast sends the names of your NASes, containers and Compose projects, their state and health, and the disks' mount paths and how full they are, to the webhook URL you give it, and nowhere else.

1. In Home Assistant, add the sensor below to `configuration.yaml` and restart Home Assistant. If the file already has a `template:` key, add the entry under that one instead of a second `template:`. Replace `ballast-<random>` with a long id of your own; the id is the only thing that protects the webhook, so make it hard to guess.
2. In Ballast, open *Settings > Home Assistant*, tick *Send my containers' state to Home Assistant*, and enter `http://<your Home Assistant>:8123/api/webhook/ballast-<random>`. Press **Send a test**: the line under it says when it was last sent, or why it failed.

From then on Ballast sends after each refresh that changes something, and every 5 minutes even when nothing has, so Home Assistant can tell when Ballast stops. Demo mode never sends.

```yaml
template:
  - triggers:
      - trigger: webhook
        webhook_id: ballast-<random>
        allowed_methods:
          - POST
        local_only: true
    sensor:
      - name: Ballast attention
        unique_id: ballast_attention
        icon: mdi:docker
        state: "{{ trigger.json.nases | sum(attribute='attention') }}"
        attributes:
          running: "{{ trigger.json.nases | sum(attribute='running') }}"
          stopped: "{{ trigger.json.nases | sum(attribute='stopped') }}"
          unreachable: "{{ trigger.json.nases | rejectattr('reachable') | map(attribute='name') | list }}"
          containers: >-
            {% set ns = namespace(names=[]) -%}
            {% for nas in trigger.json.nases -%}
              {% for c in nas.containers if c.status == 'attention' -%}
                {% set ns.names = ns.names + [c.name ~ ' on ' ~ nas.name] -%}
              {% endfor -%}
            {% endfor -%}
            {{ ns.names }}
          sent_at: "{{ trigger.json.sent_at }}"
```

`local_only: true` lets only devices on your own network call the webhook. Leave it that way unless Ballast reaches Home Assistant from outside (through Nabu Casa, for example).

That gives you `sensor.ballast_attention`: how many containers need attention across all your NASes. This automation (*Settings > Automations & scenes > Create automation > Edit in YAML*) tells your phone when that goes above zero, and when Ballast has gone quiet for 15 minutes. Use your own notify action in place of `notify.notify`, for example `notify.mobile_app_<your phone>`.

```yaml
alias: Ballast needs attention
triggers:
  - trigger: numeric_state
    entity_id: sensor.ballast_attention
    above: 0
    id: attention
  - trigger: template
    value_template: >-
      {% set sent = state_attr('sensor.ballast_attention', 'sent_at') %}
      {{ sent is not none and now() - as_datetime(sent) > timedelta(minutes=15) }}
    id: quiet
actions:
  - action: notify.notify
    data:
      title: Ballast
      message: >-
        {% if trigger.id == 'quiet' -%}
          Ballast hasn't checked in for 15 minutes.
        {%- else -%}
          {% set n = states('sensor.ballast_attention') | int(0) -%}
          {{ n }} {{ 'needs' if n == 1 else 'need' }} attention:
          {{ state_attr('sensor.ballast_attention', 'containers') | join(', ') }}
        {%- endif %}
mode: single
```

What Ballast sends, as JSON with a POST:

```json
{"source": "ballast", "version": "1.4.0", "sent_at": "2026-12-15T22:31:00-05:00",
 "nases": [{"name": "nas", "reachable": true, "error": null, "running": 9, "attention": 2, "stopped": 1,
            "disks": [{"mount": "/share/CACHEDEV1_DATA", "percent": 93}],
            "containers": [{"name": "plex", "project": "media", "state": "running", "health": "healthy",
                            "status": "ok", "update_available": false}]}]}
```

`status` is `ok`, `attention` or `stopped`, by the same rules as the tray dot and the counts in the list; hidden containers aren't sent. A NAS that can't be reached comes with `"reachable": false`, its `error`, and no containers or disks.

## What's different from the Mac version

- Tray icon and popup window instead of a menu bar item and popover; Windows notifications, with Restart and Logs buttons, instead of macOS notifications; Ctrl+Alt+B instead of ⌥⌘B.
- Works with more than Synology: the agent finds Docker on QNAP, Asustor, Unraid, TrueNAS SCALE, OpenMediaVault and plain Linux, and the new Inline mode needs nothing installed, for systems that wipe `/usr/local/bin` at reboot.
- Windows' OpenSSH can't share one connection between commands, so every refresh opens a new SSH connection. It's quick on a LAN; if you notice it on a slow link, raise the refresh interval.
- Setup is a wizard in the app that asks for the NAS password once; the PowerShell scripts are still there for the command line.
- Optional *Start Ballast when I sign in to Windows* setting (off by default).

## Privacy

Ballast stores no passwords: the setup wizard uses your NAS password once and forgets it, and after that Ballast signs in with its own SSH key. Settings and history are in `%APPDATA%\Ballast`: `settings.json`, with each NAS's connection in its list, and a `history-<id>.json` per NAS. Settings from 1.2 or earlier move into this layout the first time 1.3 starts, with your hidden and muted containers and the history. 1.3 keeps a copy of the old settings as `settings-1.2.json`, and copies `history.json` rather than moving it. Ballast 1.2 can't read 1.3's settings, so to go back to 1.2, rename that file to `settings.json`. The only traffic beyond your network is two checks, each with its own switch under Settings > General (plus Home Assistant, if you turn it on and point it outside your network; see below):

- the image-update check, which asks the image's registry (Docker Hub, GHCR, lscr.io and so on) for the current digest;
- the new-version check, which asks GitHub (`api.github.com`) once a day for the latest Ballast for Windows release. It sends nothing but the request itself, with Ballast's version in the User-Agent.

[Home Assistant](#home-assistant) is off by default. When you turn it on under *Settings > Home Assistant*, Ballast sends the names of your NASes, containers and Compose projects, their state and health, and the disks' mount paths and how full they are to the webhook URL you give it, and only there. That is usually a Home Assistant on your own network; if you give an outside address, such as a Nabu Casa one, it goes to that address. The webhook URL is kept in `settings.json`; its id works like a password for that webhook, since anyone who has it can send to it, so keep the file to yourself.

## Building

Every push and pull request runs the [Build](.github/workflows/build.yml) workflow on GitHub:

1. On Linux: checks the NAS scripts with `sh -n` and runs the unit tests, which run the real agent script against a fake Docker.
2. On Windows: checks that the PowerShell setup scripts parse in Windows PowerShell 5.1, builds the single-file `Ballast.exe`, starts it with `--smoke-test` (demo data; it opens the popup, checks its CPU, memory and disk figures, every Settings tab (on the Home Assistant tab, the URL check and the demo's polite refusal to send), History, a logs window and the setup wizard, checks the Home Assistant data against the list's counts and posts it once to a listener on 127.0.0.1, shows each kind of notification, then quits; then it starts again with two demo NASes, checks each has its section, and switches the second one off to check that the first one's rows, the tray dot, its notifications and what Home Assistant would get stay as they were), builds the installer with Inno Setup, then installs and uninstalls it silently.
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

## License and credit

Ballast is © Bryan Manio and contributors, licensed under the GNU General Public License v3.0. This port is a derivative work under the same license: the NAS scripts are the original's with the changes marked at the top of `ballast-agent`, and the C# code is a translation of the original Swift. See `NOTICE`.
