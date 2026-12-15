# Setup Wizard Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A first-run setup wizard that takes a user from nothing to a verified NAS connection without PowerShell, re-runnable from Settings and the tray.

**Architecture:** All setup logic lives in `Ballast.Core/Setup/` behind two interfaces (`INasConnector` for the one-time password session, `ILocalSsh` for `ssh-keygen`/`ssh-keyscan`/`known_hosts` on this PC), orchestrated by `SetupRunner`, which reports progress and returns the settings to save. SSH.NET implements `INasConnector`; a fake implements both for demo mode and tests. `SetupWizardForm` (Windows Forms) is a thin page flow over `SetupRunner`. Everyday refreshes are untouched (`SshContainerSource` + `ssh.exe`).

**Tech Stack:** .NET 8, Windows Forms, SSH.NET (NuGet `SSH.NET`, MIT), xunit.

**Spec:** `docs/superpowers/specs/2026-12-14-setup-wizard-design.md` (read it; this plan argues from it).

## Global Constraints

- `Ballast.Core` stays `net8.0`, no Windows-only APIs; tests run on ubuntu-latest in CI (`build.yml` line 32). Tools resolve like `SshContainerSource.DefaultSshExecutable()`: `%SystemRoot%\System32\OpenSSH\<tool>.exe` on Windows if present, else the bare name.
- The NAS password is never stored, logged, put in a process argument or a command line, or shown in "Show details". It reaches the NAS only as stdin of `sudo -S -p ''` or as the SSH.NET password.
- Never overwrite or remove an existing `known_hosts` entry; a changed host key stops setup.
- The key is always `<home>\.ssh\id_ballast` (ed25519, no passphrase, comment `ballast`).
- Settings are saved only after the `ssh.exe` check (`SshContainerSource.CheckAsync`) passes.
- Everything touching files takes a `home` folder parameter (real: `%USERPROFILE%`; demo/tests: a temp folder).
- Single-file publish must keep working (`dotnet publish ... -p:PublishSingleFile=true`).
- American English, plain words in UI text; error texts from the spec's table.
- Add SSH.NET to `NOTICE` (name, MIT, URL).

## Review Focus

1. Password containing shell metacharacters (`'`, `$`, `"`, spaces, `\`) — sudo still gets it verbatim via stdin; nothing breaks or leaks. Test in Task 2.
2. Host given as an IP, or with a non-22 port — `known_hosts` lookups/writes use `[host]:port` only when port ≠ 22, and the saved destination is `ssh://user@host:port`. Test in Task 3 and Task 4.
3. Re-run on an already-set-up NAS — trusted host skips the trust prompt, existing key reused, no duplicate `authorized_keys` line (script uses `grep -qxF`). Test in Task 4.
4. Cancel mid-setup (window closed during step 6) — no settings saved, the session is disposed, no unobserved exception. Test in Task 4 (cancellation token) and smoke test in Task 7.
5. User name with a leading `-` or spaces, host with spaces — rejected on page 4 before connecting (same rule as `deploy-key.ps1`: `^[A-Za-z0-9_.@:%\[\]-]+$`, no leading `-`). Test in Task 4.

---

### Task 1: SSH.NET dependency and the per-NAS setup plan

**Files:**
- Modify: `src/Ballast.Core/Ballast.Core.csproj` (add `<PackageReference Include="SSH.NET" Version="<current stable>" />`)
- Create: `src/Ballast.Core/Setup/SetupPlan.cs`
- Modify: `NOTICE`
- Test: `tests/Ballast.Core.Tests/SetupPlanTests.cs`

**Interfaces:**
- Produces:
  - `public enum KeyMethod { Simple, RootOwned, PasteInUi }`
  - `public enum SudoFallback { None, TellUserToAllowInUi, SwitchToInstalled }`
  - `public sealed record SetupPlan(NasType Nas, KeyMethod Key, bool InstallAgent, SudoFallback Fallback, string DefaultUser, IReadOnlyList<string> Checklist, string? PasteLocation, string SudoRefusedText)`
  - `public static SetupPlan SetupPlan.For(NasType type)`

- [ ] **Step 1: Write failing tests** `PlanMatchesSpec` (theory over all 8 types):
  - Synology, OpenMediaVault, Linux → `Key == RootOwned`, `InstallAgent == true`, `Fallback == None`
  - QNAP, Asustor → `Simple`, `InstallAgent == false`, `Fallback == None`
  - TerraMaster → `Simple`, `false`, `SwitchToInstalled`
  - Unraid → `PasteInUi`, `false`, `None`, `PasteLocation` contains `"Users > root"`
  - TrueNas → `PasteInUi`, `false`, `TellUserToAllowInUi`, `PasteLocation` contains `"Credentials > Users"`
  - every plan: `Checklist.Count` is 2 or 3, `DefaultUser` equals the user part of `NasPreset.For(type).ExampleDestination`, no checklist line mentions `PowerShell` or `.ps1`.
- [ ] **Step 2:** `dotnet test tests/Ballast.Core.Tests -c Release --filter SetupPlan` → FAIL (type missing).
- [ ] **Step 3:** Implement `SetupPlan.For`. Checklist lines are the NAS-side steps of each `NasPreset.Steps` rewritten short (where to turn SSH on; which account; which Docker app). `SudoRefusedText` per spec ("This account can't run admin commands (sudo). Use an administrator account." for RootOwned/Installed types; the TrueNAS "tick Allow all sudo commands with no password" text for TrueNAS).
- [ ] **Step 4:** Tests pass; `dotnet build Ballast.Windows.sln -c Release` passes.
- [ ] **Step 5:** Commit `Add SSH.NET and the per-NAS setup plan`.

### Task 2: Shell scripts the wizard sends

**Files:**
- Create: `src/Ballast.Core/Setup/SetupScripts.cs`
- Test: `tests/Ballast.Core.Tests/SetupScriptsTests.cs`

**Interfaces:**
- Produces (all pure, `static class SetupScripts`):
  - `string AddKeySimple(string publicKey)` — the `-Simple` script from `nas/deploy-key.ps1` lines ~79-92, ported verbatim (POSIX sh, LF).
  - `string StageAndRunWithSudo(string dir, IReadOnlyDictionary<string,string> files, string command)` — `mkdir -p dir`, one `cat > 'dir/name' <<'BALLAST_EOF'` here-doc per file, `cd dir && sudo -S -p '' <command>; rc=$?; rm -rf dir; exit $rc`.
  - `string NewStagingDir()` → `/tmp/ballast-setup.<8 random [a-z0-9]>`
  - `string Redact(string text, string password)` — replaces every occurrence with `••••`; empty password returns text unchanged.
  - `bool IsValidPublicKey(string key)` — the regex from `deploy-key.ps1`.
- Consumes: `BundledAgent.KeyInstaller()`, `BundledAgent.Installer()`, `BundledAgent.Script()`.

- [ ] **Step 1: Failing tests:**
  - `AddKeySimple` output contains `grep -qxF`, `/etc/config/ssh/authorized_keys`, the key once, no `\r`.
  - `StageAndRunWithSudo` contains `sudo -S -p ''`, one here-doc per file, `rm -rf /tmp/ballast-setup.`; a file body containing `BALLAST_EOF` on its own line throws `ArgumentException`.
  - `Redact("x p@$s'w0rd y", "p@$s'w0rd") == "x •••• y"`.
  - Running `StageAndRunWithSudo` with `files = {"t.sh": "echo ok"}`, command `sh t.sh` through `/bin/sh` with a fake `sudo` on PATH (a script that reads one stdin line into `$pw`, asserts it equals the test password `a'b$c "d\e`, then execs the rest) prints `ok` and exit 0 — skip on Windows (`[SkippableFact]` not available: use `if (OperatingSystem.IsWindows()) return;`). This pins Review Focus 1.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement. The password is not a parameter of any script builder.
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit `Add the scripts the setup wizard sends`.

### Task 3: This PC's side: key, known_hosts, keyscan

**Files:**
- Create: `src/Ballast.Core/Setup/LocalSsh.cs`
- Test: `tests/Ballast.Core.Tests/LocalSshTests.cs`

**Interfaces:**
- Produces:
  - `public enum HostKeyStatus { Unknown, Matches, Changed }`
  - `public sealed record HostKeyInfo(string Type, string Base64, string Sha256Fingerprint)` (fingerprint as `SHA256:` + unpadded base64 of SHA-256 of the key blob)
  - `public interface ILocalSsh { Task<string> EnsureKeyAsync(CancellationToken ct); Task<HostKeyStatus> CheckHostAsync(string host, int port, HostKeyInfo key, CancellationToken ct); Task TrustHostAsync(string host, int port, HostKeyInfo seen, CancellationToken ct); }` — `EnsureKeyAsync` returns the public key text.
  - `public sealed class LocalSsh(string home) : ILocalSsh`
  - `public static string KnownHostsName(string host, int port)` → `host` or `[host]:port`
  - `public static HostKeyInfo HostKeyInfo.From(string type, byte[] blob)`
  - In `Setup/SetupError.cs`: `public enum SetupErrorKind { Unreachable, SshOff, WrongPassword, SshNotAllowed, SudoRefused, SudoNeedsTty, DockerNotFound, KeyNotAccepted, HostKeyChanged, HostKeyMismatch, HostKeyRejected, KeyHasPassphrase, BadInput, Canceled, Other }` and `public sealed class SetupException(SetupErrorKind kind, string message, string details = "") : Exception` (`Kind`, `Details`; `message` is the spec table's plain sentence; `details` already redacted)
- Behavior: key via `ssh-keygen -q -t ed25519 -f <home>/.ssh/id_ballast -N "" -C ballast` (arguments as a list, not a shell string); missing `.pub` regenerated with `ssh-keygen -y -f`; a passphrase-protected key (`-y` fails) throws `SetupException(SetupErrorKind.KeyHasPassphrase)`. `CheckHostAsync` runs `ssh-keygen -F <KnownHostsName> -f <home>/.ssh/known_hosts`; no output → Unknown; any listed key equal to `seen` → Matches; otherwise Changed. `TrustHostAsync` runs `ssh-keyscan -p <port> -T 5 <host>`, requires `seen` among the results (else `SetupErrorKind.HostKeyMismatch`), appends every scanned line not already present (rewriting the host field to `KnownHostsName`), creating `.ssh` and the file if needed.

- [ ] **Step 1: Failing tests** (temp home, real `ssh-keygen` from PATH; skip a test if the tool isn't found):
  - `EnsureKey_CreatesOnceAndReuses` — two calls return the same text starting `ssh-ed25519 `, ending ` ballast`.
  - `EnsureKey_RebuildsMissingPub`.
  - `KnownHostsName("nas", 22) == "nas"`, `KnownHostsName("10.0.0.5", 2222) == "[10.0.0.5]:2222"`.
  - `CheckHost_UnknownMatchesChanged` — write a `known_hosts` with one ed25519 line for `nas`; same key → Matches; other key → Changed; host `other` → Unknown; same for `[nas]:2222`.
  - `Fingerprint_MatchesSshKeygen` — `HostKeyInfo.From` fingerprint equals `ssh-keygen -lf` output's `SHA256:` field for a generated key.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement with `ProcessRunner.RunAsync`.
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit `Add key and known_hosts handling for setup`.

### Task 4: SetupRunner

**Files:**
- Create: `src/Ballast.Core/Setup/SetupRunner.cs`, `src/Ballast.Core/Setup/INasConnector.cs`, `src/Ballast.Core/Setup/FakeNas.cs`
- Test: `tests/Ballast.Core.Tests/SetupRunnerTests.cs`

**Interfaces:**
- Consumes: Task 1 `SetupPlan`, Task 2 `SetupScripts`, Task 3 `ILocalSsh`, `HostKeyInfo`, `HostKeyStatus`, `SetupErrorKind`, `SetupException`.
- Produces:
  - `public interface INasSession : IAsyncDisposable { Task<(int Exit, string Out, string Err)> RunAsync(string command, string? stdin, CancellationToken ct); }`
  - `public interface INasConnector { Task<INasSession> ConnectAsync(string host, int port, string user, string password, Func<HostKeyInfo, Task<bool>> acceptHostKey, CancellationToken ct); }` — `acceptHostKey` returning false aborts with `SetupErrorKind.HostKeyRejected`.
  - `public enum SetupStep { SignIn, Key, AddKey, InstallAgent, Check }`, `public enum StepState { Running, Done, Failed, Skipped }`
  - `public sealed record SetupRequest(NasType Nas, string Host, int Port, string User, string Password)`
  - `public sealed record SetupResult(AppSettings Settings, AgentCheck Check, int? ContainerCount)`
  - `public sealed class SetupRunner(INasConnector nas, ILocalSsh local, Func<AppSettings, CancellationToken, Task<AgentCheck>> check, Func<AppSettings, CancellationToken, Task<int?>> countContainers)` with
    - `event Action<SetupStep, StepState, string?>? Progress`
    - `Func<HostKeyInfo, Task<bool>> ConfirmNewHost { get; set; }` (UI shows page 5)
    - `Func<string, Task<bool>> ConfirmKeyPasted { get; set; }` (PasteInUi: shows the public key; true = "I've pasted it")
    - `static string? Validate(SetupRequest r)` → plain error text or null
    - `Task<SetupResult> RunAsync(SetupRequest r, AppSettings current, CancellationToken ct)` — never mutates `current`; returns a new `AppSettings` copy of `current` with `NasPreset.ApplyTo` applied, `SshDestination` = `user@host` or `ssh://user@host:port`, and `UseSudo`/`AgentMode` adjusted per the sudo probe.
  - `FakeNasConnector` / `FakeLocalSsh` (public, used by demo mode): scripted outcomes, record every command and stdin; constructor flag `wrongPassword`.
- Order inside `RunAsync` (spec "What setup does"): Validate → host-key check via `local.CheckHostAsync` inside `acceptHostKey` (Matches → true; Unknown → `ConfirmNewHost`, then `local.TrustHostAsync`; Changed → throw `HostKeyChanged`) → `EnsureKeyAsync` → add key per `KeyMethod` (RootOwned: `StageAndRunWithSudo(dir, {install-key.sh, key.pub}, "sh install-key.sh <user> <dir>/key.pub")` with stdin = password + "\n") → sudo probe for Inline plans: run `sh -s -- check` with `BundledAgent.Script()` as stdin, no sudo (the agent's own Docker lookup); exit 0 → `UseSudo=false`, else `sudo -n true` exit 0 → `UseSudo=true`, else apply `Fallback` (TellUserToAllowInUi → throw `SudoRefused` with `plan.SudoRefusedText`; SwitchToInstalled → set `AgentMode.Installed`, `UseSudo=true`, and run InstallAgent) → InstallAgent if `plan.InstallAgent` or switched (`StageAndRunWithSudo(dir, {install.sh, ballast-agent}, "sh install.sh")`) → `check(settings)` then `countContainers(settings)`.
- Error mapping: SSH.NET exceptions are mapped in Task 5; here map `sudo` stderr containing `incorrect password`/`not in the sudoers` → `SudoRefused`, `a terminal is required`/`no tty present` → `SudoNeedsTty`, `check` throwing `BallastException` with `DockerNotFound` → `DockerNotFound`, `SshAuthFailed`/`HostKeyUnverified` → `KeyNotAccepted`. Every `details` passes through `SetupScripts.Redact`.

- [ ] **Step 1: Failing tests** with the fakes:
  - `HappyPath_Qnap` — progress sequence SignIn, Key, AddKey Done, InstallAgent Skipped, Check Done; result destination `admin@nas`; `UseSudo == false` when the fake says docker works without sudo; `current` unchanged.
  - `HappyPath_Synology` — two sudo commands sent, each with stdin `== password + "\n"`, and no recorded command text contains the password (Constraint: never in a command line).
  - `Port2222_DestinationIsUri` — `ssh://admin@nas:2222` and `TrustHostAsync` called with port 2222.
  - `UnknownHost_AsksThenTrusts`; `KnownHost_DoesNotAsk`; `ChangedHost_Stops` (throws `HostKeyChanged`, `check` never called); `RejectedHost_Stops`.
  - `TrueNas_NoSudo_ShowsUiInstruction` — fake: docker needs sudo, `sudo -n` fails → `SudoRefused` with message containing `Allow all sudo commands`.
  - `TerraMaster_NoSudo_SwitchesToInstalled` — result `AgentMode.Installed`, install.sh staged.
  - `Unraid_PasteKey` — `ConfirmKeyPasted` gets the public key; false → `Canceled`.
  - `CheckFails_NothingReturned` — `check` throws `DockerNotFound` → `SetupException(DockerNotFound)`, `Progress` last = (Check, Failed).
  - `WrongPassword_FromConnector` — fake connector throws `SetupException(WrongPassword)`; message equals the spec text.
  - `Canceled_DisposesSession` — cancel during AddKey → `Canceled`, fake session disposed.
  - `Validate_RejectsBadInput` — host `"-oProxyCommand=x"`, user `"a b"`, empty password, port 0 → non-null; `("nas.local", 22, "admin", "pw")` → null.
  - `Password_NeverInDetails` — fake makes sudo fail echoing stdin to stderr; exception `details` contains `••••`, not the password.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → PASS (all tests, not just these).
- [ ] **Step 5:** Commit `Add SetupRunner and the fake NAS`.

### Task 5: SSH.NET connector

**Files:**
- Create: `src/Ballast.Core/Setup/SshNetConnector.cs`
- Test: `tests/Ballast.Core.Tests/SshNetConnectorTests.cs`

**Interfaces:**
- Consumes: `INasConnector`, `INasSession`, `HostKeyInfo.From`, `SetupException`.
- Produces: `public sealed class SshNetConnector : INasConnector` and `internal static SetupException SshNetConnector.Map(Exception e, string host)`.
- Approach: `ConnectionInfo` with `PasswordAuthenticationMethod` **and** `KeyboardInteractiveAuthenticationMethod` answering every prompt with the password (QNAP and some others only offer keyboard-interactive). `HostKeyReceived`: build `HostKeyInfo` from `e.HostKeyName` and `e.HostKey`, `e.CanTrust = await acceptHostKey(...)` (block on the task; SSH.NET's event is sync). Connect timeout 10 s. `RunAsync`: `client.CreateCommand(command)`, write `stdin` to `cmd.CreateInputStream()` then close it, `ExecuteAsync(ct)` (or `BeginExecute` + cancellation → `cmd.CancelAsync()`), return exit status, stdout, stderr.
- `Map`: `SocketException` HostNotFound/TimedOut → `Unreachable`; ConnectionRefused → `SshOff`; `SshAuthenticationException` → `WrongPassword`; `SshConnectionException` with disconnect reason "no more authentication methods"/`ProtocolError` during auth → `SshNotAllowed`; `OperationCanceledException` → `Canceled`; anything else → `Other` with type name + message as details.

- [ ] **Step 1: Failing tests** for `Map` only (no network): each exception above → expected kind; messages contain the host name.
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement. **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit `Add the SSH.NET connector for setup`.

### Task 6: The wizard window

**Files:**
- Create: `src/Ballast.Windows/SetupWizardForm.cs`
- Modify: `src/Ballast.Windows/TrayApp.cs` (add `public void ShowSetup()`, single instance like `ShowSettings`; build the runner: real = `SshNetConnector` + `LocalSsh(%USERPROFILE%)` + check/count via a fresh `SshContainerSource` from the candidate settings; demo = `FakeNasConnector` + `FakeLocalSsh` + fake check returning Docker `27.1` and 10 containers)

**Interfaces:**
- Consumes: Task 4 `SetupRunner`, `SetupRequest`, `SetupResult`, `SetupException`, `SetupPlan.For`.
- Produces: `internal sealed class SetupWizardForm(TrayApp app) : Form` with `public int PageIndex { get; }` and `public void GoTo(int page)` (smoke test uses them); pages 1-7 exactly as the spec's sketch.
- Behavior: page 4 prefills from `app.Settings` (host/user/port parsed from `SshDestination`; an alias with no `@` shows "Your current setup uses an SSH config name. Change it under Settings > Advanced." and starts blank); Next on page 4 calls `SetupRunner.Validate`, shows its text inline. Page 5 appears only via `ConfirmNewHost`. Page 6 runs `RunAsync` with a `CancellationTokenSource` canceled on close; ✓/✗/spinner per `Progress`; failure shows `SetupException.Message`, "Show details" toggles a read-only box with `Details`, buttons Back / Try again. On success: copy result settings into `app.Settings` (only the connection fields + `NasType`), `HasCompletedOnboarding = true`, `Save()`, `app.SettingsChanged()`, page 7 shows "Connected to <destination>." plus "Docker <version>, <n> containers"; its Start-with-Windows checkbox reads/writes `Settings.StartWithWindows` (disabled in demo, as in `SettingsForm`). Password box cleared when leaving page 6 or closing.
- Look: same `Font`/DPI settings and `Theme` colors as `SettingsForm`; NAS list as large `RadioButton`s with a gray hint line each; no instructions box anywhere.

- [ ] **Step 1:** Implement the form and `TrayApp.ShowSetup()`.
- [ ] **Step 2:** `dotnet build Ballast.Windows.sln -c Release` → 0 errors, 0 new warnings.
- [ ] **Step 3:** `publish\Ballast.exe --demo` by hand: walk pages 1→7 on the fake NAS, then again choosing a host that triggers the fake wrong-password, confirm the message and "Show details".
- [ ] **Step 4:** Commit `Add the setup wizard window`.

### Task 7: Wire it in: first run, tray, popup, Settings, smoke test

**Files:**
- Modify: `src/Ballast.Windows/TrayApp.cs` (first-run line ~85 → `ShowSetup()`; tray menu "Set up…" after "Settings…")
- Modify: `src/Ballast.Windows/PopupForm.cs:217` → "Set up your NAS connection. Click to set it up."; the not-configured banner action opens `ShowSetup()`
- Modify: `src/Ballast.Windows/SettingsForm.cs` (Connection tab: status line "Connected to <dest> (<NAS name>)" or "Not set up yet", button "Run setup again…"/"Set up…" → `_app.ShowSetup()` and close Settings; the existing fields + Test connection inside a collapsible "Advanced" group, collapsed by default; remove `_nasType` dropdown and `_steps` box; `NasType` keeps its saved value)
- Modify: `src/Ballast.Windows/Program.cs` `SmokeTest` (after the popup: `app.ShowSetup()`, then for pages 0..6 `GoTo(i)` + `Shot($"setup-{i+1}", …)`, then close; keep the rest)

- [ ] **Step 1:** Implement.
- [ ] **Step 2:** Build, then `publish\Ballast.exe --smoke-test --screenshots %TEMP%\ballast-shots` → exit code 0, `setup-1.png`..`setup-7.png` present. Look at them.
- [ ] **Step 3:** Delete `%APPDATA%\Ballast\demo\settings.json`, run `--demo`: first start opens the wizard, not Settings. Tray menu shows "Set up…".
- [ ] **Step 4:** All tests pass: `dotnet test tests/Ballast.Core.Tests -c Release`.
- [ ] **Step 5:** Commit `Open the wizard on first run and from Settings, tray and popup`.

### Task 8: Docs and the real NAS

**Files:**
- Modify: `README.md` ("Set up" section: the wizard first; the scripts become "Prefer the command line?"; per-NAS notes trimmed to what the wizard doesn't say)

- [ ] **Step 1:** Update README; `python ...` not needed: check American English by eye.
- [ ] **Step 2:** Publish (`dotnet publish` as in `build.yml`), run against Chris's QNAP (Fennell-NAS) with him at the keyboard for the password: full run, then a re-run (no trust page, `authorized_keys` has the key once: check with `grep -c ballast ~/.ssh/authorized_keys` over the new key sign-in). Confirms QNAP's text menu doesn't interfere with SSH.NET exec.
- [ ] **Step 3:** Commit `Document the setup wizard`.

**Added on Chris's word (2026-12-14): screenshots in the README.**
- README "Screenshots" section shows the wizard, from the `screenshots` branch like the others: Which NAS? (`setup-2.png`), Get it ready (`setup-3.png`), Setting up (`setup-6.png`) and Done (`setup-7.png`), each with a plain alt text; the "Set up" section leads with one wizard picture too.
- Fix the old `settings-1.png` alt text to match the tidied Connection tab.
- `build.yml`: next to the `popup.png` check, also fail when `setup-1.png` is missing, so the README never points at a picture CI didn't make. CI already copies every `*.png` to the branch, so nothing else changes there.
- The pictures appear once a build is started by hand (Actions > Build > Run workflow) on main, or on a release tag. Say so in the hand-off.
