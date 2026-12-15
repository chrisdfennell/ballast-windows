// Ballast for Windows — GPL-3.0.
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ballast.Core.Setup;

/// <summary>The lines of the wizard's "Setting up" page, in the order they run.</summary>
public enum SetupStep { SignIn, Key, AddKey, InstallAgent, Check }

public enum StepState { Running, Done, Failed, Skipped }

/// <summary>What the wizard's pages collected. The password lives only as long as this run.</summary>
public sealed record SetupRequest(NasType Nas, string Host, int Port, string User, string Password);

/// <summary>
/// A finished setup: what the check through ssh.exe found, and the NAS it passed with: a new profile, or a
/// copy of the one set up again with the same id. The caller adds it to <see cref="AppSettings.Nases"/> or replaces it there.
/// </summary>
public sealed record SetupResult(NasProfile Profile, AgentCheck Check, int? ContainerCount);

/// <summary>
/// Runs setup for one NAS: signs in once with the password, puts Ballast's key on the NAS, installs
/// the agent where that NAS needs it, and proves the result with the same check a refresh makes.
/// It saves nothing: the caller saves <see cref="SetupResult.Profile"/> when <see cref="RunAsync"/> returns.
/// <see cref="Progress"/> and the two questions arrive on the context <see cref="RunAsync"/> was called
/// from, so a window that calls it from its own thread hears them there.
/// </summary>
/// <param name="check">The everyday check, through ssh.exe with the key, for the NAS about to be saved.</param>
/// <param name="countContainers">How many containers a refresh with those settings lists; null when it can't say.</param>
public sealed class SetupRunner(
    INasConnector nas,
    ILocalSsh local,
    Func<NasProfile, CancellationToken, Task<AgentCheck>> check,
    Func<NasProfile, CancellationToken, Task<int?>> countContainers)
{
    /// <summary>Each step as it starts and ends. The text is what a finished check found, or why a step failed.</summary>
    public event Action<SetupStep, StepState, string?>? Progress;

    /// <summary>Asked on first contact with a host: is this fingerprint your NAS? Nothing is trusted unless it says yes.</summary>
    public Func<HostKeyInfo, Task<bool>> ConfirmNewHost { get; set; } = _ => Task.FromResult(false);

    /// <summary>For a NAS that keeps keys in its own settings: shows the public key to paste there. True once it is pasted.</summary>
    public Func<string, Task<bool>> ConfirmKeyPasted { get; set; } = _ => Task.FromResult(false);

    // The name goes into user@host for ssh.exe and into a command line on the NAS, so only what is inert in both.
    private static readonly Regex UserName = new(@"^[A-Za-z0-9_.@-]+\z", RegexOptions.Compiled);

    /// <summary>What is wrong with the request, in plain words, or null when setup can start.</summary>
    public static string? Validate(SetupRequest r)
    {
        if (r.Host.Length == 0) return "Enter your NAS's address.";
        try { LocalSsh.KnownHostsName(r.Host, r.Port); }
        catch (SetupException e) { return e.Message; }
        if (r.User.Length == 0) return "Enter the user name you sign in to the NAS with.";
        if (!UserName.IsMatch(r.User) || r.User.StartsWith('-'))
            return "That user name has characters Ballast can't use. Use letters, digits, dots, dashes and underscores.";
        // ssh://a@b@nas:2222 reads differently to OpenSSH and to .NET's Uri.
        if (r.Port != 22 && r.User.Contains('@'))
            return "A user name with @ only works on SSH port 22. Use port 22, or an account without @.";
        return r.Password.Length == 0 ? "Enter that user's password." : null;
    }

    /// <summary>
    /// Runs every step and returns the NAS to save: a copy of <paramref name="current"/> (the NAS being set up again,
    /// which is never changed), or a new one when it is null. A step that fails throws a <see cref="SetupException"/> and nothing is returned.
    /// </summary>
    public async Task<SetupResult> RunAsync(SetupRequest r, NasProfile? current, CancellationToken ct)
    {
        var step = SetupStep.SignIn;
        void Report(StepState state, string? text = null) => Progress?.Invoke(step, state, text);
        void Start(SetupStep next) { step = next; Report(StepState.Running); }

        // No ConfigureAwait(false) below: the reports and questions are promised on the caller's context.
        INasSession? session = null;
        try
        {
            if (Validate(r) is { } problem) throw new SetupException(SetupErrorKind.BadInput, problem);
            var plan = SetupPlan.For(r.Nas);

            Start(SetupStep.SignIn);
            session = await SignInAsync(r, ct);
            Report(StepState.Done);

            Start(SetupStep.Key);
            var publicKey = await local.EnsureKeyAsync(ct);
            Report(StepState.Done);

            Start(SetupStep.AddKey);
            switch (plan.Key)
            {
                case KeyMethod.Simple:
                    // Piped into sh, as deploy-key.ps1 -Simple does it.
                    var added = await session.RunAsync("sh -s", SetupScripts.AddKeySimple(publicKey), ct);
                    if (added.Exit != 0) throw new SetupException(SetupErrorKind.Other, CouldNotAddKey, Output(added));
                    break;
                case KeyMethod.RootOwned:
                    // Validate let only shell-inert characters into the user name.
                    await RunWithSudoAsync(session, r, plan,
                        new() { ["install-key.sh"] = BundledAgent.KeyInstaller(), ["key.pub"] = publicKey },
                        dir => $"sh install-key.sh {r.User} {dir}/key.pub", CouldNotAddKey, ct);
                    // install-key.sh may have restarted sshd, which on some NAS (DSM) ends the sessions it had.
                    // A new one, with the password this run already has, for the steps after it.
                    var old = session;
                    session = null;
                    await old.DisposeAsync();
                    session = await SignInAsync(r, ct);
                    break;
                default:
                    if (!await ConfirmKeyPasted(publicKey)) throw new OperationCanceledException();
                    break;
            }
            Report(StepState.Done);

            var settings = current is null ? new NasProfile() : JsonSerializer.Deserialize<NasProfile>(JsonSerializer.Serialize(current))!;
            NasPreset.For(r.Nas).ApplyTo(settings);
            // ssh.exe takes a port only in the ssh:// form, where an IPv6 address needs brackets.
            settings.SshDestination = r.Port == 22 ? $"{r.User}@{r.Host}"
                : $"ssh://{r.User}@{(r.Host.Contains(':') ? $"[{r.Host}]" : r.Host)}:{r.Port}";
            settings.ReachabilityPort = r.Port;
            if (settings.Name.Trim().Length == 0) settings.Name = settings.EffectiveLanHost;

            // Finding out about sudo has no line of its own. When it stops setup, the Docker check is what failed.
            step = SetupStep.Check;
            var install = plan.InstallAgent || await NeedsInstalledAgentAsync(session, plan, settings, ct);

            step = SetupStep.InstallAgent;
            if (install)
            {
                Report(StepState.Running);
                await RunWithSudoAsync(session, r, plan,
                    new() { ["install.sh"] = BundledAgent.Installer(), ["ballast-agent"] = BundledAgent.Script() },
                    _ => "sh install.sh", "Couldn't install the Ballast agent on the NAS.", ct);
                settings.AgentPath = SshContainerSource.DefaultAgentPath; // where install.sh puts it
                Report(StepState.Done);
            }
            else Report(StepState.Skipped);

            Start(SetupStep.Check);
            var found = await CheckAsync(r, settings, ct);
            int? count = null;
            try { count = await countContainers(settings, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { /* the check passed: a listing that fails now doesn't undo setup */ }
            Report(StepState.Done, $"Docker {found.DockerServerVersion}" + (count is { } n ? $", {n} container{(n == 1 ? "" : "s")}" : ""));
            return new SetupResult(settings, found, count);
        }
        catch (Exception e)
        {
            // Whatever went wrong leaves as one kind of error, with the password taken out.
            var failure = e switch
            {
                // The connector can't know where this kind of NAS allows a password over SSH; the plan does.
                SetupException { Kind: SetupErrorKind.SshNotAllowed } s =>
                    new SetupException(s.Kind, SetupPlan.For(r.Nas).SshNotAllowedText, SetupScripts.Redact(s.Details, r.Password)),
                SetupException { Kind: SetupErrorKind.HostKeyChanged } s =>
                    new SetupException(s.Kind, s.Message, SetupScripts.Redact($"{s.Details}\n\n{ForgetOldKey(r)}".Trim(), r.Password)),
                SetupException s => new SetupException(s.Kind, s.Message, SetupScripts.Redact(s.Details, r.Password)),
                OperationCanceledException => new SetupException(SetupErrorKind.Canceled, "Setup was canceled."),
                _ => new SetupException(SetupErrorKind.Other, "Setup ran into a problem it didn't expect.",
                    SetupScripts.Redact($"{e.GetType().Name}: {e.Message}", r.Password)),
            };
            Report(StepState.Failed, failure.Message);
            throw failure;
        }
        finally
        {
            if (session is not null) await session.DisposeAsync();
        }
    }

    private async Task<INasSession> SignInAsync(SetupRequest r, CancellationToken ct) =>
        await nas.ConnectAsync(r.Host, r.Port, r.User, r.Password,
            await local.KnownKeyTypesAsync(r.Host, r.Port, ct), key => AcceptHostKeyAsync(r, key, ct), ct);

    /// <summary>The way forward after a NAS was reset, for the user to take: Ballast never removes a known_hosts entry.</summary>
    private static string ForgetOldKey(SetupRequest r)
    {
        var name = LocalSsh.KnownHostsName(r.Host, r.Port);
        return "If you reset or reinstalled this NAS, a new fingerprint is expected. Remove the old one with this command " +
            "in a terminal, then run setup again. If you didn't, leave it: something else may be answering at this address.\n" +
            $"    ssh-keygen -R {(name.StartsWith('[') ? $"\"{name}\"" : name)}";
    }

    private const string CouldNotAddKey = "Couldn't add the key to the NAS.";

    /// <summary>The connector's question about the key the NAS showed, answered from known_hosts and, on first contact, by the user.</summary>
    private async Task<bool> AcceptHostKeyAsync(SetupRequest r, HostKeyInfo key, CancellationToken ct)
    {
        switch (await local.CheckHostAsync(r.Host, r.Port, key, ct))
        {
            case HostKeyStatus.Matches:
                return true;
            case HostKeyStatus.Changed:
                throw new SetupException(SetupErrorKind.HostKeyChanged,
                    $"This isn't the NAS this PC knew as {r.Host}: it has a different fingerprint now. Nothing on this PC was changed.",
                    $"{r.Host} showed a {key.Type} key with the fingerprint {key.Sha256Fingerprint}.");
            default:
                if (!await ConfirmNewHost(key)) return false;
                await local.TrustHostAsync(r.Host, r.Port, key, ct);
                return true;
        }
    }

    /// <summary>
    /// Stages the files and runs one command with sudo. The script is the remote command itself,
    /// so its standard input is free for the password, which only sudo reads.
    /// </summary>
    private static async Task RunWithSudoAsync(INasSession session, SetupRequest r, SetupPlan plan,
        Dictionary<string, string> files, Func<string, string> command, string failed, CancellationToken ct)
    {
        var dir = SetupScripts.NewStagingDir();
        // Never stopped halfway: install-key.sh rewrites sshd_config, and a cut there can leave the NAS without SSH.
        var ran = await session.RunAsync(SetupScripts.StageAndRunWithSudo(dir, files, command(dir)), r.Password + "\n", CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        if (ran.Exit == 0) return;

        var said = ran.Err.ToLowerInvariant();
        throw SudoRefused.Any(said.Contains)
            ? new SetupException(SetupErrorKind.SudoRefused, plan.SudoRefusedText, Output(ran))
            : SudoNeedsTty.Any(said.Contains)
            ? new SetupException(SetupErrorKind.SudoNeedsTty,
                "This NAS only lets sudo run from a terminal, so Ballast can't run admin commands on it. Turn off \"requiretty\" in its sudo settings, then try again.",
                Output(ran))
            : new SetupException(SetupErrorKind.Other, failed, Output(ran));
    }

    // What sudo says, in lower case, when it won't run the command for this account or this password.
    // The second row is sudo-rs, the sudo of Ubuntu 25.10 and later.
    private static readonly string[] SudoRefused =
    [
        "incorrect password", "not in the sudoers", "is not allowed to", "may not run sudo",
        "authentication failed", "incorrect authentication attempt", "i'm afraid i can't do that",
    ];

    private static readonly string[] SudoNeedsTty = ["a terminal is required", "no tty present", "must have a tty"];

    /// <summary>
    /// On a NAS where nothing is installed: does Docker answer this account without sudo, or with
    /// sudo and no password? Sets <c>UseSudo</c> to match. True when neither works and this kind of
    /// NAS gets the installed agent and its one-script sudo rule in that case.
    /// </summary>
    private static async Task<bool> NeedsInstalledAgentAsync(INasSession session, SetupPlan plan, NasProfile settings, CancellationToken ct)
    {
        // The agent's own check, sent the way a refresh sends it: it finds Docker and asks for its version.
        var direct = await session.RunAsync("sh -s -- check", BundledAgent.Script(), ct);
        if (direct.Exit == 0) { settings.UseSudo = false; return false; }

        var sudo = await session.RunAsync("sudo -n true", null, ct);
        if (sudo.Exit == 0) { settings.UseSudo = true; return false; }

        switch (plan.Fallback)
        {
            case SudoFallback.TellUserToAllowInUi:
                throw new SetupException(SetupErrorKind.SudoRefused, plan.SudoRefusedText, $"{Output(direct)}\n{Output(sudo)}".Trim());
            case SudoFallback.SwitchToInstalled:
                settings.AgentMode = AgentMode.Installed;
                settings.UseSudo = true;
                return true;
            default:
                return false; // the preset stands; the check through ssh.exe says what is wrong in its own words
        }
    }

    /// <summary>The proof that everyday use will work: the real check, with the settings about to be saved.</summary>
    private async Task<AgentCheck> CheckAsync(SetupRequest r, NasProfile settings, CancellationToken ct)
    {
        try
        {
            return await check(settings, ct);
        }
        catch (BallastException e)
        {
            throw e.Kind switch
            {
                BallastErrorKind.DockerNotFound => new SetupException(SetupErrorKind.DockerNotFound,
                    $"Signed in, but no Docker: install {DockerApp(r.Nas)} and start it.", e.Message),
                BallastErrorKind.SshAuthFailed or BallastErrorKind.HostKeyUnverified => new SetupException(SetupErrorKind.KeyNotAccepted,
                    "The key was added but the NAS isn't accepting it. Check that key sign-in is allowed.", e.Message),
                _ => new SetupException(SetupErrorKind.Other, $"{e.Title}. {e.Hint}", e.Message),
            };
        }
    }

    /// <summary>What Docker is called where this NAS installs it.</summary>
    private static string DockerApp(NasType nas) => nas switch
    {
        NasType.Synology => "Container Manager",
        NasType.Qnap => "Container Station",
        NasType.Asustor => "Docker Engine",
        NasType.TerraMaster => "Docker Manager",
        _ => "Docker",
    };

    private static string Output((int Exit, string Out, string Err) ran) => $"{ran.Err.Trim()}\n{ran.Out.Trim()}".Trim();
}
