# Setup wizard: design

Date: 2026-12-14. Status: draft, waiting for Chris's approval.

## Why

Chris installed Ballast, opened it, and could not get it connected. Today the
first run opens the Settings window on its Connection tab: a read-only box of
instructions that sends you to PowerShell to run `nas\deploy-key.ps1` (and, for
Synology-style systems, `nas\deploy.ps1`), seven fields at once (three of them
rarely needed), and "Test connection" at the bottom. The NAS password has to be
typed into a console, two or three times on Synology, because Windows' OpenSSH
client can't take a password from another program.

Success: someone who has never used SSH starts Ballast, answers a few plain
questions, types their NAS password once, and ends on "Connected" with their
containers in the tray, without opening PowerShell or reading a README.

## Goals

1. A setup wizard that opens on first start (instead of Settings) and can be
   run again at any time from Settings and from the tray menu.
2. No PowerShell: the wizard makes the SSH key, puts it on the NAS, installs
   the agent where that NAS needs it, trusts the NAS's host key, and runs the
   real connection check itself.
3. The NAS password is typed once, in a normal password box, and is never
   stored or logged.
4. Works for every NAS type in `NasPreset.All`.
5. A tidier Settings Connection tab: a status line with "Run setup again", and
   the existing fields moved under "Advanced".

## Non-goals

- Finding the NAS on the network by itself (mDNS/SSDP scan). Maybe later.
- Changing how Ballast talks to the NAS day to day: refreshes keep using
  Windows' `ssh.exe` with the key, exactly as now.
- Redesigning the popup, History, or the General/Hidden/About tabs.
- Removing the `nas\*.ps1` scripts: they stay for people who prefer them.

## Anti-goals (failure even if it "works")

- Storing the password anywhere, or writing it to the log or the details box.
- Trusting a host key without showing it on first contact, or overwriting a
  known host key that changed (that's the warning sign of a different machine).
- Doing more to the NAS than the scripts do today.
- Breaking an existing working setup: someone already connected who never
  opens the wizard sees no change.

## Constraints

- .NET 8, Windows Forms, the existing single-file publish
  (`PublishSingleFile`, self-contained, win-x64). GPL-3.0.
- `Ballast.Core` stays cross-platform and holds all testable logic; the tests
  (`tests\Ballast.Core.Tests`) run in CI on every push.
- Everyday SSH stays `ssh.exe` with `BatchMode=yes`, so the wizard's result has
  to be something `ssh.exe` accepts unattended: a key with no passphrase that
  `SshContainerSource.IdentityFiles()` offers, and a `known_hosts` entry.

## Approaches considered

| | How | Trade-off |
|---|---|---|
| **A. In-app setup (picked)** | Ballast gets an SSH library (SSH.NET, MIT license) used only by the wizard: it signs in with the password, adds the key, runs the installers. | One new dependency and more code, but no console window and one password prompt. The only option that removes the part Chris got stuck on. |
| B. Wizard runs the scripts | Same pages; "Set up sign-in" opens a PowerShell window running `deploy-key.ps1`, then the wizard checks the result. | Less code, reuses tested scripts, but the console window and 2-3 password prompts stay. |
| C. Prettier guide | The instructions split into pages with copy buttons. | Cheap, but the user still runs the scripts. Doesn't fix the problem. |

Chris picked **A** on 2026-12-14.

## The design

### Where it opens

- First start: `TrayApp` opens the wizard where it opens `SettingsForm(firstRun: true)` today
  (`!Settings.IsConfigured || !Settings.HasCompletedOnboarding`).
- Settings > Connection: a "Run setup again…" button.
- Tray menu: "Set up…" under "Settings…".
- The popup's "Set up your NAS connection. Click to open Settings." becomes "…Click to set it up." and opens the wizard.
- Closing the wizard before it finishes changes no settings; the tray keeps showing "Not set up yet".
- In demo mode (`--demo`) the wizard runs against a fake NAS, so it can be tried and screenshot without hardware.

### Pages

One window (about 560 x 520, same font and theme as Settings), Back / Next / Cancel at the bottom.

```
1  Welcome         "Let's connect Ballast to your NAS."  · link: "Just look around (demo)"
2  Which NAS?      big radio list of the 8 NAS types, one-line hint each
3  Get it ready    2-3 checkboxes from the preset, NAS-side only:
                   ☐ SSH is turned on (where: Control Panel > …)
                   ☐ Container Station / Container Manager / Docker is installed
                   "Next" works without ticking; the boxes are a checklist, not a gate
4  Sign in         NAS address [qnap.local      ]   User [admin ]   Password [••••••]
                   "Different SSH port" link reveals Port [22]
5  Is this your NAS?   shown only on first contact with this host:
                   "First time connecting to qnap.local. Its fingerprint is SHA256:6qT6…"
                   "On your own network this is normal." [Trust it] [Cancel]
6  Setting up      live checklist, each line ✓ / ✗ / spinner:
                   ✓ Signed in
                   ✓ Made a key for Ballast on this PC
                   ✓ Added the key to the NAS
                   ✓ Installed the Ballast agent          (Installed-mode NAS types only)
                   ✓ Checked Docker: Docker 27.1, 23 containers
                   on ✗: a plain sentence + "Show details" + [Back] [Try again]
7  Done            "Connected to admin@qnap.local."  ☐ Start Ballast when I sign in to Windows
                   [Open Ballast]
```

Settings are saved only when page 6 succeeds, then `HasCompletedOnboarding = true`
and `_app.SettingsChanged()`, as `SettingsForm.Save()` does.

Re-running the wizard prefills NAS type, address, user and port from the current
settings and skips page 5 when the host is already trusted.

### What setup does (page 6), per NAS type

All in `Ballast.Core`, behind an interface so tests can use a fake NAS:

1. **Sign in** with SSH.NET using the address, port, user and password. SSH.NET's
   host-key callback compares against `%USERPROFILE%\.ssh\known_hosts`:
   - known and matching: continue;
   - unknown: show page 5; on "Trust it", append `<host> <type> <base64>`
     (`[host]:port` when the port isn't 22) to `known_hosts`;
   - known but different: stop with "This isn't the NAS this PC knew as <host>…"
     and change nothing.
2. **Key**: use `%USERPROFILE%\.ssh\id_ballast` if it exists, otherwise create it
   with Windows' `ssh-keygen.exe -t ed25519 -N "" -C ballast`, as `deploy-key.ps1`
   does. Always `id_ballast` (never a personal key, which may have a passphrase):
   `IdentityFiles()` already offers it first.
3. **Add the key**, using the same scripts the `.ps1` files send today:
   - QNAP, Asustor, TerraMaster: the `-Simple` script from
     `deploy-key.ps1` (append to `~/.ssh/authorized_keys`; on QNAP also to
     `/etc/config/ssh/authorized_keys`).
   - Unraid, TrueNAS SCALE: copy-and-paste into the NAS's own UI (see below).
   - Synology, OpenMediaVault, Other Linux: the embedded `install-key.sh`
     (`BundledAgent.KeyInstaller()`), run as `sudo -S -p '' sh install-key.sh <user> <keyfile>`
     with the password on standard input.
4. **Install the agent**, only when the preset's mode is Installed: the embedded
   `install.sh` and `ballast-agent`, run with `sudo -S` the same way.
5. **Check**: run the real `SshContainerSource.CheckAsync()` through `ssh.exe`
   with the key, exactly as a refresh does, and show Docker's version and how
   many containers `FetchAsync()` returns. This is the proof that everyday use
   will work, not just the SSH.NET session.

The saved settings are the preset's defaults (`NasPreset.ApplyTo`) plus
`SshDestination = user@host` (or `ssh://user@host:port` for another port).

### Details settled after the builder check (Vickie's calls)

- **Sudo on Inline types (TrueNAS SCALE, TerraMaster).** Before saving, setup asks
  the NAS whether `docker` works for this user without sudo (root, or in the
  docker group). If it does, `UseSudo = false`. If not, it tries `sudo -n true`:
  passwordless sudo works, so keep `UseSudo = true`. Otherwise: TrueNAS shows
  "In TrueNAS: Credentials > Users > <user> > tick Allow all sudo commands with
  no password, then Try again" (as today's steps do); TerraMaster switches to
  Installed mode and runs step 4 (the agent plus its one-script sudo rule), which
  is what today's steps tell people to do with `deploy.ps1`. The "sudo refused"
  error text is per preset, not one generic sentence.
- **Unraid and TrueNAS keys.** Both keep SSH keys in their own settings
  (Unraid on the flash drive, TrueNAS in its config database), so a key added
  to the file can vanish at reboot. For these two, step 3 shows the public key
  with a Copy button and where to paste it (Unraid: Users > root > SSH
  authorized keys; TrueNAS: Credentials > Users > <user> > Authorized Keys),
  then "I've pasted it" continues to step 5. Still no PowerShell.
- **Key re-runs.** `id_ballast` with no `.pub` gets one from `ssh-keygen -y`.
  If `id_ballast` turns out to have a passphrase, stop and say so (it was not
  made by Ballast). Adding the key again never adds a second identical line
  (the scripts already check). `install-key.sh` only edits and restarts sshd
  when its line is missing, so a re-run on Synology changes nothing there.
- **Staging files.** Same as the `.ps1` scripts: one exec over SSH.NET's
  `SshClient` that writes the files into `/tmp/ballast-setup.<random>` with
  here-docs, then runs them, then `rm -rf` of that folder. A failed cleanup is
  logged, not an error. No SFTP.
- **sudo with the password.** Plain exec with the password on stdin
  (`sudo -S -p ''`), no PTY. If sudo demands a terminal (`requiretty`), say so
  plainly and stop. QNAP's text menu only appears for interactive sign-in;
  exec bypasses it as `ssh.exe` does. Check this on Fennell-NAS first.
- **Host keys and ssh.exe.** After "Trust it", setup runs Windows'
  `ssh-keyscan.exe` for the host (and port), checks that the key SSH.NET showed
  is among the results, and writes all of them, so `ssh.exe` accepts whichever
  type it prefers. "Already trusted" and "changed" are decided with
  `ssh-keygen -F <host>` (handles hashed entries and `[host]:port`), not by
  parsing the file.
- **Success.** Setup succeeds when `CheckAsync()` through `ssh.exe` passes. The
  container count is shown when `FetchAsync()` works; 0 containers is still
  success. Nothing on the NAS is rolled back on failure (the key and agent are
  harmless and a re-run reuses them); nothing is saved on the PC.
- **Address.** The wizard takes a host name or IP. If the current
  `SshDestination` is an `ssh\config` alias, the wizard says so on page 4 and
  leaves it to Advanced. "Hostname for links" and "Remote hostname" are left as
  they are (blank means derived from the address, as today).
- **Start with Windows.** Page 7's checkbox is the existing `StartWithWindows`
  setting, showing its current value (off on a first run).
- **Demo / tests.** The fake NAS covers the happy path plus "wrong password",
  for screenshots. Everything that touches files takes a home folder, so demo
  mode and the tests use a temp folder and never touch the real `.ssh`.

### Errors, in plain words

| What happened | What the page says |
|---|---|
| Can't reach the address | "Can't reach qnap.local. Check the address, and that this PC is on the same network." |
| Port closed | "qnap.local answered, but SSH is off. Turn it on (page 3) and try again." |
| Wrong password | "The NAS said no to that user name and password." |
| Account may not use SSH | "SSH sign-in isn't allowed for admin on this NAS (QTS: Edit Access Permission)." |
| sudo refused | "This account can't run admin commands (sudo). Use an administrator account." |
| Docker not found | "Signed in, but no Docker: install Container Station and start it." |
| Key still refused by ssh.exe | "The key was added but the NAS isn't accepting it. Check that key sign-in is allowed." |

"Show details" shows the command output with the password removed.

### Settings > Connection, tidied

```
 Connected to admin@qnap.local (QNAP)        [Run setup again…]
 ▸ Advanced
     SSH destination, Hostname for links, Remote hostname,
     Agent, Agent path, Use sudo, SSH program, [Test connection]
```

The NAS-type dropdown and the instructions box go away (the wizard owns both).
When nothing is set up yet the line reads "Not set up yet" and the button "Set up…".

### Testing

- Core unit tests (they run in CI): which steps each preset gets; the
  `known_hosts` line for port 22 and other ports; a changed host key stops
  setup; the sudo commands get the password on stdin and never in arguments;
  the password never appears in step output or errors; error mapping for the
  table above; nothing is saved when a step fails.
- The fake NAS (demo mode) walks every page, so the existing screenshot run in
  `Program.cs` adds wizard screenshots.
- By hand: Chris's QNAP (Fennell-NAS) end to end, then a re-run (trusted host,
  existing key, no duplicate key line).

## Left to the builder

- Page layout details, wording polish, icons, spinner style.
- Class and file names; how the wizard pages are split in code.
- SSH.NET version (current stable that supports .NET 8 and ed25519 host keys),
  and adding it to `NOTICE`.
- How the fake NAS is wired into demo mode.
- Whether page 3's hints reuse `NasPreset.Steps` or get new short strings (new
  ones are fine; the long steps text can then be dropped).

## Added 2026-12-18: a server where key sign-in already works

Why: the wizard always asked for the password, to put `id_ballast` on the NAS. A
server where SSH key sign-in already works and password sign-in is off (good
practice, common on a Linux VM) could only be added by editing settings.json.

- *Sign in* has a check box, "I can already sign in to it with an SSH key". On,
  it shows *SSH destination* (`user@host`, a host, or a Host name from the ssh
  config), *Address for links* (`LanHost`, for a config name) and the same
  optional port; no user or password box. A NAS whose saved destination is a
  config name (also `ssh://name:port`) opens with it on.
- Left empty, *Address for links* falls back to the destination's host, so that
  host has to resolve in DNS (browsers don't read the ssh config); otherwise
  setup asks for the address before running the check.
- `SetupRunner.RunWithKeyAsync(KeySetupRequest)`: no SSH.NET, no key made or
  added, nothing written to `known_hosts`; the other steps report Skipped and
  only *Check Docker* shows. It runs the everyday check through ssh.exe (the
  user's own keys and ssh config) with the preset's NAS type, `AgentMode.Inline`
  and `UseSudo = false`; when Docker doesn't answer without sudo it checks once
  more with `sudo -n`. Saved only when that passes, as before.
- Installed mode is not offered on this path: installing the agent needs sudo
  with the password. The page says so and points to the password setup.
- Failures in plain words: the key refused ("set up with a password instead"),
  an unknown fingerprint ("sign in once with ssh in a terminal", never trusted
  for the user), sudo wanting a password ("add the account to the docker group").
- Demo mode: any destination works; one with "wrong" in it is refused.
