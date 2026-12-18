// Ballast for Windows — GPL-3.0.
using Ballast.Core;
using Ballast.Core.Setup;
using Xunit;

namespace Ballast.Core.Tests;

/// <summary>The setup run against the fake NAS: no network, no ssh tools, no files.</summary>
public sealed class SetupRunnerTests
{
    // With the characters a shell would trip over: it may only ever travel as standard input.
    const string Password = "s3cret pass'word$\"\\";

    static readonly AgentCheck Docker = new(1, "/usr/bin/docker", "27.1", "(sent with each call)", 0);

    readonly List<(SetupStep Step, StepState State, string? Text)> _progress = [];
    readonly List<NasProfile> _checked = [];
    readonly List<HostKeyInfo> _asked = [];
    readonly List<string> _pasted = [];
    FakeLocalSsh _local = new();
    Func<NasProfile, Task<AgentCheck>> _check = _ => Task.FromResult(Docker);
    Func<Task<int?>> _count = () => Task.FromResult<int?>(23);
    bool _trust = true, _pastedIt = true, _resolves = true;

    SetupRunner Runner(INasConnector nas)
    {
        var runner = new SetupRunner(nas, _local,
            (settings, _) => { _checked.Add(settings); return _check(settings); },
            (_, _) => _count())
        {
            ConfirmNewHost = key => { _asked.Add(key); return Task.FromResult(_trust); },
            ConfirmKeyPasted = key => { _pasted.Add(key); return Task.FromResult(_pastedIt); },
            Resolves = (_, _) => Task.FromResult(_resolves),
        };
        runner.Progress += (step, state, text) => _progress.Add((step, state, text));
        return runner;
    }

    Task<SetupResult> Run(INasConnector nas, NasType type, string user = "admin", int port = 22, CancellationToken ct = default) =>
        Runner(nas).RunAsync(new SetupRequest(type, "nas", port, user, Password), null, ct);

    Task<SetupException> Fails(INasConnector nas, NasType type, CancellationToken ct = default) =>
        Assert.ThrowsAsync<SetupException>(() => Run(nas, type, ct: ct));

    (SetupStep, StepState)[] Steps => _progress.Select(p => (p.Step, p.State)).ToArray();

    /// <summary>The commands that went through sudo with the password on standard input.</summary>
    static List<(string Command, string? Stdin)> Sudo(FakeNasConnector nas) =>
        nas.Commands.Where(c => c.Command.Contains("sudo -S -p ''")).ToList();

    // ---- the happy paths ----

    [Fact]
    public async Task HappyPath_Qnap()
    {
        var nas = new FakeNasConnector();
        var current = new NasProfile { Name = "Old NAS", SshDestination = "old@elsewhere", NasType = NasType.Synology, RemoteHost = "nas.tailnet" };

        var result = await Runner(nas).RunAsync(new SetupRequest(NasType.Qnap, "nas", 22, "admin", Password), current, default);

        (SetupStep, StepState)[] expected =
        [
            (SetupStep.SignIn, StepState.Running), (SetupStep.SignIn, StepState.Done),
            (SetupStep.Key, StepState.Running), (SetupStep.Key, StepState.Done),
            (SetupStep.AddKey, StepState.Running), (SetupStep.AddKey, StepState.Done),
            (SetupStep.InstallAgent, StepState.Skipped),
            (SetupStep.Check, StepState.Running), (SetupStep.Check, StepState.Done),
        ];
        Assert.Equal(expected, Steps);
        Assert.Equal("Docker 27.1, 23 containers", _progress[^1].Text);

        Assert.Equal("admin@nas", result.Profile.SshDestination);
        Assert.Equal(NasType.Qnap, result.Profile.NasType);
        Assert.Equal(AgentMode.Inline, result.Profile.AgentMode);
        Assert.False(result.Profile.UseSudo); // Docker answered this account without sudo
        Assert.Same(Docker, result.Check);
        Assert.Equal(23, result.ContainerCount);
        Assert.Same(result.Profile, Assert.Single(_checked)); // what was checked is what comes back
        Assert.Equal(1, nas.SignIns);

        // A copy of the NAS being set up again: same id, everything setup doesn't decide is kept, the one in use untouched.
        Assert.Equal(current.Id, result.Profile.Id);
        Assert.Equal("Old NAS", result.Profile.Name);
        Assert.Equal("nas.tailnet", result.Profile.RemoteHost);
        Assert.NotSame(current, result.Profile);
        Assert.Equal("old@elsewhere", current.SshDestination);
        Assert.Equal(NasType.Synology, current.NasType);
        Assert.Equal(AgentMode.Installed, current.AgentMode);
        Assert.True(current.UseSudo);

        // The key went in with deploy-key.ps1's -Simple script, piped into sh as the script does it.
        Assert.Contains(("sh -s", SetupScripts.AddKeySimple(FakeLocalSsh.PublicKey)), nas.Commands);
        Assert.Empty(Sudo(nas));
        Assert.True(nas.Disposed);
    }

    [Fact]
    public async Task NewNas_GetsItsOwnIdAndItsHostAsName()
    {
        var first = await Run(new FakeNasConnector(), NasType.Qnap);
        var second = await Run(new FakeNasConnector(), NasType.Qnap);

        Assert.NotEqual(first.Profile.Id, second.Profile.Id);
        Assert.Equal("nas", first.Profile.Name);
    }

    [Fact]
    public async Task HappyPath_Synology()
    {
        var nas = new FakeNasConnector();

        var result = await Run(nas, NasType.Synology, user: "chris");

        var sudo = Sudo(nas);
        Assert.Equal(2, sudo.Count);
        Assert.All(sudo, c => Assert.Equal(Password + "\n", c.Stdin));
        Assert.All(nas.Commands, c => Assert.DoesNotContain(Password, c.Command)); // never in a command line

        // install-key.sh with the key next to it, then install.sh with the agent next to it.
        Assert.Matches(@"cat > '(/tmp/ballast-setup\.[a-z0-9]{8})/install-key\.sh' <<", sudo[0].Command);
        Assert.Contains(FakeLocalSsh.PublicKey + "\n", sudo[0].Command);
        Assert.Matches(@"sudo -S -p '' sh install-key\.sh chris /tmp/ballast-setup\.[a-z0-9]{8}/key\.pub; rc=", sudo[0].Command);
        Assert.Matches(@"cat > '/tmp/ballast-setup\.[a-z0-9]{8}/ballast-agent' <<", sudo[1].Command);
        Assert.Contains("sudo -S -p '' sh install.sh; rc=", sudo[1].Command);

        Assert.Equal("chris@nas", result.Profile.SshDestination);
        Assert.Equal(AgentMode.Installed, result.Profile.AgentMode);
        Assert.True(result.Profile.UseSudo);
        Assert.Equal(SshContainerSource.DefaultAgentPath, result.Profile.AgentPath);
        Assert.Contains((SetupStep.InstallAgent, StepState.Running), Steps);
        Assert.Contains((SetupStep.InstallAgent, StepState.Done), Steps);
        // An Installed NAS always goes through the agent's sudo rule: nothing to find out first.
        Assert.DoesNotContain(nas.Commands, c => c.Command is "sh -s -- check" or "sudo -n true");
    }

    [Fact]
    public async Task InstallingTheAgent_PointsTheSettingsAtIt()
    {
        var current = new NasProfile { AgentPath = "/opt/old/ballast-agent" };

        var result = await Runner(new FakeNasConnector()).RunAsync(new SetupRequest(NasType.Linux, "nas", 22, "chris", Password), current, default);

        Assert.Equal(SshContainerSource.DefaultAgentPath, result.Profile.AgentPath); // where install.sh puts it
        Assert.Equal("/opt/old/ballast-agent", current.AgentPath);
    }

    [Fact]
    public async Task Port2222_DestinationIsUri()
    {
        var result = await Run(new FakeNasConnector(), NasType.Qnap, port: 2222);

        Assert.Equal("ssh://admin@nas:2222", result.Profile.SshDestination);
        Assert.Equal(("nas", 2222), Assert.Single(_local.Trusted.Select(t => (t.Host, t.Port))));
        Assert.Equal(2222, result.Profile.ReachabilityPort); // the port that is known to answer
    }

    [Fact]
    public async Task Ipv6Address_GetsBracketsInTheUri()
    {
        var runner = Runner(new FakeNasConnector());

        var other = await runner.RunAsync(new SetupRequest(NasType.Qnap, "fd00::5", 2222, "admin", Password), null, default);
        var standard = await runner.RunAsync(new SetupRequest(NasType.Qnap, "fd00::5", 22, "admin", Password), null, default);

        Assert.Equal("ssh://admin@[fd00::5]:2222", other.Profile.SshDestination);
        Assert.Equal("admin@fd00::5", standard.Profile.SshDestination);
    }

    // ---- the host key ----

    [Fact]
    public async Task UnknownHost_AsksThenTrusts()
    {
        var nas = new FakeNasConnector();

        await Run(nas, NasType.Qnap);

        Assert.Equal(nas.HostKey, Assert.Single(_asked));
        Assert.Equal(("nas", 22, nas.HostKey), Assert.Single(_local.Trusted));
    }

    [Fact]
    public async Task KnownHost_DoesNotAsk()
    {
        _local = new FakeLocalSsh { Status = HostKeyStatus.Matches, KnownKeyTypes = ["ssh-rsa"] };
        var nas = new FakeNasConnector();

        await Run(nas, NasType.Qnap);

        Assert.Empty(_asked);
        Assert.Empty(_local.Trusted); // known_hosts already has it
        Assert.Equal("ssh-rsa", Assert.Single(nas.PreferredHostKeyTypes)); // so the NAS shows the key this PC knows
    }

    [Fact]
    public async Task ChangedHost_Stops()
    {
        _local = new FakeLocalSsh { Status = HostKeyStatus.Changed };
        var nas = new FakeNasConnector();

        var e = await Fails(nas, NasType.Qnap);

        Assert.Equal(SetupErrorKind.HostKeyChanged, e.Kind);
        Assert.Contains("This isn't the NAS this PC knew as nas", e.Message);
        // The way forward for a NAS that was reset, which Ballast itself never takes.
        Assert.Contains("ssh-keygen -R nas", e.Details);
        Assert.Empty(_asked); // a changed key is never a question
        Assert.Empty(_local.Trusted);
        Assert.Empty(nas.Commands);
        Assert.Empty(_checked);
        Assert.Equal((SetupStep.SignIn, StepState.Failed, e.Message), _progress[^1]);
    }

    [Fact]
    public async Task ChangedHost_OnAnotherPort_NamesItsKnownHostsEntry()
    {
        _local = new FakeLocalSsh { Status = HostKeyStatus.Changed };

        var e = await Assert.ThrowsAsync<SetupException>(() => Run(new FakeNasConnector(), NasType.Qnap, port: 2222));

        Assert.Equal(SetupErrorKind.HostKeyChanged, e.Kind);
        Assert.Contains("ssh-keygen -R \"[nas]:2222\"", e.Details);
    }

    [Fact]
    public async Task RejectedHost_Stops()
    {
        _trust = false;
        var nas = new FakeNasConnector();

        var e = await Fails(nas, NasType.Qnap);

        Assert.Equal(SetupErrorKind.HostKeyRejected, e.Kind);
        Assert.Single(_asked);
        Assert.Empty(_local.Trusted);
        Assert.Empty(nas.Commands);
        Assert.Empty(_checked);
    }

    // ---- sudo on a NAS where nothing is installed ----

    [Fact]
    public async Task TrueNas_NoSudo_ShowsUiInstruction()
    {
        var nas = new FakeNasConnector { DockerNeedsSudo = true };

        var e = await Fails(nas, NasType.TrueNas);

        Assert.Equal(SetupErrorKind.SudoRefused, e.Kind);
        Assert.Contains("Allow all sudo commands", e.Message);
        Assert.Contains("sudo: a password is required", e.Details);
        Assert.Empty(_checked);
        Assert.Equal((SetupStep.Check, StepState.Failed, e.Message), _progress[^1]);
        Assert.True(nas.Disposed);
    }

    [Fact]
    public async Task TrueNas_PasswordlessSudo_KeepsSudo()
    {
        var result = await Run(new FakeNasConnector { DockerNeedsSudo = true, PasswordlessSudo = true }, NasType.TrueNas);

        Assert.True(result.Profile.UseSudo);
        Assert.Equal(AgentMode.Inline, result.Profile.AgentMode);
        Assert.Contains((SetupStep.InstallAgent, StepState.Skipped), Steps);
    }

    [Fact]
    public async Task TrueNas_DockerWithoutSudo_TurnsSudoOff()
    {
        var nas = new FakeNasConnector();

        var result = await Run(nas, NasType.TrueNas);

        Assert.False(result.Profile.UseSudo); // the preset says sudo; this account doesn't need it
        Assert.Equal(AgentMode.Inline, result.Profile.AgentMode);
        // Asked with the agent itself, as this account, the way a refresh will run it.
        Assert.Contains(("sh -s -- check", BundledAgent.Script()), nas.Commands);
        Assert.DoesNotContain(nas.Commands, c => c.Command == "sudo -n true");
    }

    [Fact]
    public async Task Qnap_DockerNeedsSudoAndThereIsNone_LeavesItToTheCheck()
    {
        var nas = new FakeNasConnector { DockerNeedsSudo = true };

        var result = await Run(nas, NasType.Qnap);

        // Nothing setup can do about it: the preset stands, and the real check says what is wrong.
        Assert.False(result.Profile.UseSudo);
        Assert.Equal(AgentMode.Inline, result.Profile.AgentMode);
        Assert.Single(_checked);
    }

    [Fact]
    public async Task TerraMaster_NoSudo_SwitchesToInstalled()
    {
        var nas = new FakeNasConnector { DockerNeedsSudo = true };

        var result = await Run(nas, NasType.TerraMaster);

        Assert.Equal(AgentMode.Installed, result.Profile.AgentMode);
        Assert.True(result.Profile.UseSudo);
        Assert.Equal(SshContainerSource.DefaultAgentPath, result.Profile.AgentPath);
        var install = Assert.Single(Sudo(nas)); // the key went in without sudo; only install.sh needs it
        Assert.Matches(@"cat > '/tmp/ballast-setup\.[a-z0-9]{8}/install\.sh' <<", install.Command);
        Assert.Contains("sudo -S -p '' sh install.sh; rc=", install.Command);
        Assert.Equal(Password + "\n", install.Stdin);
        Assert.Contains((SetupStep.InstallAgent, StepState.Running), Steps);
        Assert.Contains((SetupStep.InstallAgent, StepState.Done), Steps);
    }

    [Fact]
    public async Task TerraMaster_PasswordlessSudo_StaysInline()
    {
        var nas = new FakeNasConnector { DockerNeedsSudo = true, PasswordlessSudo = true };

        var result = await Run(nas, NasType.TerraMaster);

        Assert.Equal(AgentMode.Inline, result.Profile.AgentMode);
        Assert.True(result.Profile.UseSudo);
        Assert.Empty(Sudo(nas));
    }

    // ---- the key ----

    [Fact]
    public async Task Unraid_PasteKey()
    {
        var nas = new FakeNasConnector();

        await Run(nas, NasType.Unraid);

        Assert.Equal(FakeLocalSsh.PublicKey, Assert.Single(_pasted));
        // Unraid keeps keys in its own settings: setup writes none itself.
        Assert.DoesNotContain(nas.Commands, c => c.Command == "sh -s" || c.Command.Contains("authorized_keys"));

        _pastedIt = false;
        _progress.Clear();
        var e = await Fails(nas, NasType.Unraid);

        Assert.Equal(SetupErrorKind.Canceled, e.Kind);
        Assert.Equal((SetupStep.AddKey, StepState.Failed, e.Message), _progress[^1]);
        Assert.Single(_checked); // only the first run got as far as the check
    }

    [Fact]
    public async Task AddingTheKeyFails_Stops()
    {
        var nas = new FakeNasConnector { Respond = (command, _) => command == "sh -s" ? (1, "", "touch: /root/.ssh/authorized_keys: Read-only file system\n") : null };

        var e = await Fails(nas, NasType.Qnap);

        Assert.Equal(SetupErrorKind.Other, e.Kind);
        Assert.Equal("Couldn't add the key to the NAS.", e.Message);
        Assert.Contains("Read-only file system", e.Details);
        Assert.Equal((SetupStep.AddKey, StepState.Failed, e.Message), _progress[^1]);
        Assert.Empty(_checked);
    }

    [Fact]
    public async Task RootOwnedKey_SignsInAgain_AsTheSshdRestartMayEndTheSession()
    {
        var nas = new FakeNasConnector { SshdRestartEndsSessions = true };

        var result = await Run(nas, NasType.Synology, user: "chris");

        Assert.Equal(2, nas.SignIns);
        Assert.Single(_asked); // the second sign-in finds the NAS trusted
        Assert.Contains(nas.Commands, c => c.Command.Contains("sudo -S -p '' sh install.sh"));
        Assert.Equal(AgentMode.Installed, result.Profile.AgentMode);
        Assert.True(nas.Disposed);
    }

    // ---- sudo with the password ----

    [Fact]
    public async Task Cancel_LetsARootScriptFinish_ThenStops()
    {
        using var cts = new CancellationTokenSource();
        var nas = new FakeNasConnector
        {
            Delay = TimeSpan.FromMilliseconds(20),
            Respond = (command, _) => { if (command.Contains("install-key.sh")) cts.Cancel(); return null; },
        };

        var e = await Fails(nas, NasType.Synology, cts.Token);

        Assert.Equal(SetupErrorKind.Canceled, e.Kind);
        // install-key.sh rewrites sshd_config: stopping it halfway could leave a NAS without SSH.
        Assert.Contains(nas.Completed, c => c.Contains("install-key.sh"));
        Assert.DoesNotContain(nas.Commands, c => c.Command.Contains("install.sh;"));
        Assert.Empty(_checked);
    }

    [Theory]
    [InlineData("Sorry, try again.\nsudo: no password was provided\nsudo: 1 incorrect password attempt\n", SetupErrorKind.SudoRefused)]
    [InlineData("chris is not in the sudoers file.  This incident will be reported.\n", SetupErrorKind.SudoRefused)]
    [InlineData("Sorry, user chris is not allowed to execute '/bin/sh install-key.sh' as root on nas.\n", SetupErrorKind.SudoRefused)]
    // sudo-rs, the sudo of Ubuntu 25.10 and later, says the same two things in other words.
    [InlineData("sudo: Authentication failed, try again.\n\nsudo: Authentication required but not attempted\n", SetupErrorKind.SudoRefused)]
    [InlineData("sudo: I'm sorry chris. I'm afraid I can't do that\n", SetupErrorKind.SudoRefused)]
    [InlineData("sudo: a terminal is required to read the password\n", SetupErrorKind.SudoNeedsTty)]
    [InlineData("sudo: no tty present and no askpass program specified\n", SetupErrorKind.SudoNeedsTty)]
    [InlineData("sudo: sorry, you must have a tty to run sudo\n", SetupErrorKind.SudoNeedsTty)]
    [InlineData("error: no such user: chris\n", SetupErrorKind.Other)]
    public async Task SudoFails_SaysWhy(string stderr, SetupErrorKind kind)
    {
        var nas = new FakeNasConnector { Respond = (command, _) => command.Contains("sudo -S") ? (1, "", stderr) : null };

        var e = await Fails(nas, NasType.Synology);

        Assert.Equal(kind, e.Kind);
        Assert.Contains(stderr.Trim(), e.Details);
        Assert.Equal((SetupStep.AddKey, StepState.Failed, e.Message), _progress[^1]);
        Assert.Empty(_checked);
        if (kind == SetupErrorKind.SudoRefused) Assert.Equal(SetupPlan.For(NasType.Synology).SudoRefusedText, e.Message);
    }

    [Fact]
    public async Task Password_NeverInDetails()
    {
        // A sudo that fails and repeats what it read, as a careless tool might.
        var nas = new FakeNasConnector { Respond = (command, stdin) => command.Contains("sudo -S") ? (1, $"read {stdin}", $"sudo: bad input {stdin}") : null };

        var e = await Fails(nas, NasType.Synology);

        Assert.Contains("••••", e.Details);
        Assert.DoesNotContain(Password, e.Details);
        Assert.DoesNotContain(Password, e.Message);
        Assert.All(_progress, p => Assert.DoesNotContain(Password, p.Text ?? ""));
    }

    [Fact]
    public async Task Password_RemovedFromAConnectorsDetailsToo()
    {
        var e = await Fails(new Throwing(new SetupException(SetupErrorKind.Other, "It broke.", $"sent {Password}")), NasType.Qnap);

        Assert.Equal("It broke.", e.Message);
        Assert.Equal("sent ••••", e.Details);
    }

    // ---- the check through ssh.exe ----

    [Fact]
    public async Task CheckFails_NothingReturned()
    {
        _check = _ => throw new BallastException(BallastErrorKind.DockerNotFound);

        var e = await Fails(new FakeNasConnector(), NasType.Qnap);

        Assert.Equal(SetupErrorKind.DockerNotFound, e.Kind);
        Assert.Equal("Signed in, but no Docker: install Container Station and start it.", e.Message);
        Assert.Equal((SetupStep.Check, StepState.Failed, e.Message), _progress[^1]);
    }

    [Theory]
    [InlineData(BallastErrorKind.SshAuthFailed)]
    [InlineData(BallastErrorKind.HostKeyUnverified)]
    public async Task CheckFails_KeyNotAccepted(BallastErrorKind kind)
    {
        _check = _ => throw new BallastException(kind, "admin@nas: Permission denied (publickey,password).");

        var e = await Fails(new FakeNasConnector(), NasType.Qnap);

        Assert.Equal(SetupErrorKind.KeyNotAccepted, e.Kind);
        Assert.Equal("The key was added but the NAS isn't accepting it. Check that key sign-in is allowed.", e.Message);
        Assert.Contains("Permission denied", e.Details);
    }

    [Fact]
    public async Task CheckFails_AnotherWay_KeepsItsOwnWords()
    {
        _check = _ => throw new BallastException(BallastErrorKind.DockerUnavailable);

        var e = await Fails(new FakeNasConnector(), NasType.Synology);

        Assert.Equal(SetupErrorKind.Other, e.Kind);
        Assert.Equal("Docker isn't responding. Start Container Manager or Container Station on the NAS.", e.Message);
    }

    [Fact]
    public async Task CountFails_IsStillSuccess()
    {
        _count = () => throw new BallastException(BallastErrorKind.Parse, "missing #end");

        var result = await Run(new FakeNasConnector(), NasType.Qnap);

        Assert.Null(result.ContainerCount);
        Assert.Equal((SetupStep.Check, StepState.Done, "Docker 27.1"), _progress[^1]);
    }

    [Fact]
    public async Task OneContainer_IsNotPlural()
    {
        _count = () => Task.FromResult<int?>(1);

        await Run(new FakeNasConnector(), NasType.Qnap);

        Assert.Equal("Docker 27.1, 1 container", _progress[^1].Text);
    }

    // ---- sign-in, cancel, input ----

    [Fact]
    public async Task WrongPassword_FromConnector()
    {
        var nas = new FakeNasConnector(wrongPassword: true);

        var e = await Fails(nas, NasType.Qnap);

        Assert.Equal(SetupErrorKind.WrongPassword, e.Kind);
        Assert.Equal("The NAS said no to that user name and password.", e.Message);
        Assert.Equal((SetupStep.SignIn, StepState.Failed, e.Message), _progress[^1]);
        Assert.Empty(nas.Commands);
        Assert.Empty(_checked);
    }

    [Theory]
    [InlineData(NasType.Qnap)]
    [InlineData(NasType.TrueNas)]
    [InlineData(NasType.Synology)]
    public async Task SshNotAllowed_SaysWhereThisNasAllowsIt(NasType type)
    {
        var e = await Fails(new Throwing(new SetupException(SetupErrorKind.SshNotAllowed, "Not allowed.", "SshAuthenticationException: (publickey)")), type);

        Assert.Equal(SetupErrorKind.SshNotAllowed, e.Kind);
        Assert.Equal(SetupPlan.For(type).SshNotAllowedText, e.Message);
        Assert.Equal("SshAuthenticationException: (publickey)", e.Details);
        Assert.Equal((SetupStep.SignIn, StepState.Failed, e.Message), _progress[^1]);
    }

    [Fact]
    public async Task Canceled_DisposesSession()
    {
        using var cts = new CancellationTokenSource();
        var nas = new FakeNasConnector { Respond = (command, _) => { if (command == "sh -s") cts.Cancel(); return null; } };

        var e = await Fails(nas, NasType.Qnap, cts.Token);

        Assert.Equal(SetupErrorKind.Canceled, e.Kind);
        Assert.True(nas.Disposed);
        Assert.Equal((SetupStep.AddKey, StepState.Failed, e.Message), _progress[^1]);
        Assert.Empty(_checked);
    }

    [Fact]
    public async Task AnUnexpectedError_ComesOutAsASetupError()
    {
        var e = await Fails(new Throwing(new InvalidOperationException($"boom {Password}")), NasType.Qnap);

        Assert.Equal(SetupErrorKind.Other, e.Kind);
        Assert.Equal("InvalidOperationException: boom ••••", e.Details);
    }

    [Theory]
    [InlineData("-oProxyCommand=x", 22, "admin", "pw")]
    [InlineData("nas local", 22, "admin", "pw")]
    [InlineData("nas;reboot", 22, "admin", "pw")]
    [InlineData("nas\n", 22, "admin", "pw")]
    [InlineData("", 22, "admin", "pw")]
    [InlineData("nas.local", 22, "a b", "pw")]
    [InlineData("nas.local", 22, "-l", "pw")]
    [InlineData("nas.local", 22, "a;id", "pw")]
    [InlineData("nas.local", 22, "$(id)", "pw")]
    [InlineData("nas.local", 22, "admin\n", "pw")]
    [InlineData("nas.local", 22, "", "pw")]
    [InlineData("nas.local", 22, "admin", "")]
    [InlineData("nas.local", 0, "admin", "pw")]
    [InlineData("nas.local", 65536, "admin", "pw")]
    // ssh://a@b@nas:2222 is read back differently by OpenSSH and by .NET's Uri.
    [InlineData("nas.local", 2222, "first.last@example.com", "pw")]
    public async Task Validate_RejectsBadInput(string host, int port, string user, string password)
    {
        var request = new SetupRequest(NasType.Synology, host, port, user, password);

        Assert.False(string.IsNullOrWhiteSpace(SetupRunner.Validate(request)));

        // And a run never gets as far as the NAS with it.
        var nas = new FakeNasConnector();
        var e = await Assert.ThrowsAsync<SetupException>(() => Runner(nas).RunAsync(request, null, default));
        Assert.Equal(SetupErrorKind.BadInput, e.Kind);
        Assert.Equal(SetupRunner.Validate(request), e.Message);
        Assert.Empty(_asked);
        Assert.Empty(nas.Commands);
    }

    [Theory]
    [InlineData("nas.local", 22, "admin", "pw")]
    [InlineData("192.168.1.20", 2222, "truenas_admin", "p w")]
    [InlineData("fd00::5", 22, "first.last@example.com", "-")]
    public void Validate_AcceptsPlainInput(string host, int port, string user, string password) =>
        Assert.Null(SetupRunner.Validate(new SetupRequest(NasType.Qnap, host, port, user, password)));

    [Fact]
    public void Validate_AtInUserName_SaysItNeedsPort22() =>
        Assert.Contains("@", SetupRunner.Validate(new SetupRequest(NasType.Qnap, "nas", 2222, "a@b", "pw")));

    // ---- a server where SSH key sign-in already works: no password ----

    Task<SetupResult> RunWithKey(INasConnector nas, string destination, int port = 22, string lanHost = "",
        NasType type = NasType.Linux, NasProfile? current = null) =>
        Runner(nas).RunWithKeyAsync(new KeySetupRequest(type, destination, port, lanHost), current, default);

    [Fact]
    public async Task WithKey_SavesInlineWithoutSudo_AndOnlyRunsTheCheck()
    {
        var nas = new FakeNasConnector();

        var result = await RunWithKey(nas, "docker-host", lanHost: "192.168.86.127");

        (SetupStep, StepState)[] expected =
        [
            (SetupStep.SignIn, StepState.Skipped), (SetupStep.Key, StepState.Skipped),
            (SetupStep.AddKey, StepState.Skipped), (SetupStep.InstallAgent, StepState.Skipped),
            (SetupStep.Check, StepState.Running), (SetupStep.Check, StepState.Done),
        ];
        Assert.Equal(expected, Steps);
        Assert.Equal("Docker 27.1, 23 containers", _progress[^1].Text);

        // Chris's VM, as it had to be typed into settings.json by hand before.
        var saved = result.Profile;
        Assert.Equal("docker-host", saved.SshDestination);
        Assert.Equal("192.168.86.127", saved.LanHost);
        Assert.Equal("192.168.86.127", saved.Name);
        Assert.Equal(NasType.Linux, saved.NasType);
        Assert.Equal(AgentMode.Inline, saved.AgentMode); // nothing to install: Installed needs the password setup
        Assert.False(saved.UseSudo);
        Assert.Same(saved, Assert.Single(_checked));

        // No password, no SSH.NET, no key of Ballast's, no known_hosts entry: only ssh.exe's own check.
        Assert.Equal(0, nas.SignIns);
        Assert.Empty(nas.Commands);
        Assert.Empty(_local.Trusted);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task WithKey_SetUpAgain_KeepsWhatItDoesNotDecide()
    {
        var current = new NasProfile { Name = "VM", SshDestination = "old@elsewhere", RemoteHost = "vm.tailnet", LanHost = "10.0.0.9" };

        var result = await RunWithKey(new FakeNasConnector(), "chris@vm.local", current: current);

        Assert.Equal(current.Id, result.Profile.Id);
        Assert.Equal("VM", result.Profile.Name);
        Assert.Equal("vm.tailnet", result.Profile.RemoteHost);
        Assert.Equal("", result.Profile.LanHost); // left empty, so links use vm.local
        Assert.Equal("vm.local", result.Profile.EffectiveLanHost);
        Assert.Equal("chris@vm.local", result.Profile.SshDestination);
        Assert.NotSame(current, result.Profile);
        Assert.Equal("old@elsewhere", current.SshDestination);
        Assert.Equal("10.0.0.9", current.LanHost);
    }

    [Theory]
    [InlineData("chris@server", 2222, "ssh://chris@server:2222")]
    [InlineData("docker-host", 2222, "ssh://docker-host:2222")]
    [InlineData("chris@fd00::5", 2222, "ssh://chris@[fd00::5]:2222")]
    [InlineData("chris@fd00::5", 22, "chris@fd00::5")]
    public async Task WithKey_AnotherPort_DestinationIsUri(string destination, int port, string saved)
    {
        var result = await RunWithKey(new FakeNasConnector(), destination, port);

        Assert.Equal(saved, result.Profile.SshDestination);
        Assert.Equal(port, result.Profile.ReachabilityPort);
    }

    [Fact]
    public async Task WithKey_ANameOnlySshKnows_NeedsTheAddressForLinks()
    {
        _resolves = false; // browsers look names up in DNS, never in the SSH config

        var e = await Assert.ThrowsAsync<SetupException>(() => RunWithKey(new FakeNasConnector(), "chris@docker-host"));

        Assert.Equal(SetupErrorKind.BadInput, e.Kind);
        Assert.Contains("docker-host", e.Message);
        Assert.Contains("Address for links", e.Message);
        Assert.Empty(_checked);

        // With one, nothing needs looking up.
        var result = await RunWithKey(new FakeNasConnector(), "chris@docker-host", lanHost: "192.168.86.127");
        Assert.Equal("192.168.86.127", result.Profile.EffectiveLanHost);
    }

    [Fact]
    public async Task Resolves_LooksTheNameUp()
    {
        var resolves = new SetupRunner(new FakeNasConnector(), _local, (_, _) => Task.FromResult(Docker), (_, _) => Task.FromResult<int?>(0)).Resolves;

        Assert.True(await resolves("localhost", default));
        Assert.True(await resolves("192.168.86.127", default));
        Assert.False(await resolves("no-such-nas.invalid", default));
    }

    [Fact]
    public async Task WithKey_DockerOnlyForRoot_TriesSudo()
    {
        _check = settings => settings.UseSudo ? Task.FromResult(Docker)
            : throw new BallastException(BallastErrorKind.DockerUnavailable);

        var result = await RunWithKey(new FakeNasConnector(), "chris@server");

        Assert.True(result.Profile.UseSudo);
        Assert.Equal(2, _checked.Count);
        Assert.Equal((SetupStep.Check, StepState.Done, "Docker 27.1, 23 containers"), _progress[^1]);
    }

    [Fact]
    public async Task WithKey_SudoWantsAPassword_SaysWhatToDo()
    {
        _check = settings => throw (settings.UseSudo
            ? new BallastException(BallastErrorKind.SudoDenied)
            : new BallastException(BallastErrorKind.DockerUnavailable));

        var e = await Assert.ThrowsAsync<SetupException>(() => RunWithKey(new FakeNasConnector(), "chris@server"));

        Assert.Equal(SetupErrorKind.SudoRefused, e.Kind);
        Assert.Contains("docker group", e.Message);
        Assert.Equal((SetupStep.Check, StepState.Failed, e.Message), _progress[^1]);
    }

    [Fact]
    public async Task WithKey_KeyRefused_PointsToThePasswordSetup()
    {
        _check = _ => throw new BallastException(BallastErrorKind.SshAuthFailed, "chris@server: Permission denied (publickey).");

        var e = await Assert.ThrowsAsync<SetupException>(() => RunWithKey(new FakeNasConnector(), "chris@server"));

        Assert.Equal(SetupErrorKind.KeyNotAccepted, e.Kind);
        Assert.Contains("password", e.Message);
        Assert.DoesNotContain("was added", e.Message); // Ballast added nothing on this path
        Assert.Contains("Permission denied", e.Details);
        Assert.Equal((SetupStep.Check, StepState.Failed, e.Message), _progress[^1]);
        Assert.Single(_checked); // a refused key isn't tried again with sudo
    }

    [Fact]
    public async Task WithKey_UnknownHostKey_SaysHowToTrustIt()
    {
        _check = _ => throw new BallastException(BallastErrorKind.HostKeyUnverified, "Host key verification failed.");

        var e = await Assert.ThrowsAsync<SetupException>(() => RunWithKey(new FakeNasConnector(), "chris@server"));

        Assert.Equal(SetupErrorKind.KeyNotAccepted, e.Kind); // Try again, once it is trusted in a terminal
        Assert.Contains("fingerprint", e.Message);
        Assert.Empty(_local.Trusted); // never trusted behind the user's back
    }

    [Fact]
    public async Task WithKey_NoDocker_SaysWhereToGetIt()
    {
        _check = _ => throw new BallastException(BallastErrorKind.DockerNotFound);

        var e = await Assert.ThrowsAsync<SetupException>(() => RunWithKey(new FakeNasConnector(), "admin@nas", type: NasType.Qnap));

        Assert.Equal(SetupErrorKind.DockerNotFound, e.Kind);
        Assert.Equal("Signed in, but no Docker: install Container Station and start it.", e.Message);
    }

    [Theory]
    [InlineData("", 22, "")]
    [InlineData("-oProxyCommand=x", 22, "")]
    [InlineData("chris@-oProxyCommand=x", 22, "")]
    [InlineData("docker host", 22, "")]
    [InlineData("chris@nas;reboot", 22, "")]
    [InlineData("$(id)@nas", 22, "")]
    [InlineData("@nas", 22, "")]
    [InlineData("chris@", 22, "")]
    [InlineData("ssh://chris@nas:2222", 22, "")]
    [InlineData("chris@nas", 0, "")]
    [InlineData("first.last@example.com@nas", 2222, "")]
    [InlineData("docker-host", 22, "-oProxyCommand=x")]
    [InlineData("docker-host", 22, "nas;reboot")]
    public async Task WithKey_Validate_RejectsBadInput(string destination, int port, string lanHost)
    {
        var request = new KeySetupRequest(NasType.Linux, destination, port, lanHost);

        Assert.False(string.IsNullOrWhiteSpace(SetupRunner.Validate(request)));

        var e = await Assert.ThrowsAsync<SetupException>(() => Runner(new FakeNasConnector()).RunWithKeyAsync(request, null, default));
        Assert.Equal(SetupErrorKind.BadInput, e.Kind);
        Assert.Equal(SetupRunner.Validate(request), e.Message);
        Assert.Empty(_checked);
    }

    [Theory]
    [InlineData("docker-host", 22, "")]
    [InlineData("docker_host", 22, "192.168.86.127")]
    [InlineData("chris@server.local", 2222, "")]
    [InlineData("first.last@example.com@nas", 22, "nas.local")]
    [InlineData("root@fd00::5", 22, "fd00::5")]
    public void WithKey_Validate_AcceptsPlainInput(string destination, int port, string lanHost) =>
        Assert.Null(SetupRunner.Validate(new KeySetupRequest(NasType.Linux, destination, port, lanHost)));

    // ---- which thread the window hears on ----

    [Fact]
    public async Task ProgressAndQuestions_ArriveOnTheCallersContext()
    {
        var window = new WindowContext();
        var seen = new List<SynchronizationContext?>();
        // Slow enough that every step really waits, as a NAS on the network makes it.
        var tick = TimeSpan.FromMilliseconds(1);
        var runner = new SetupRunner(new FakeNasConnector { Delay = tick }, new FakeLocalSsh { Delay = tick },
            async (_, _) => { await Task.Delay(1).ConfigureAwait(false); return Docker; },
            async (_, _) => { await Task.Delay(1).ConfigureAwait(false); return 3; })
        {
            ConfirmNewHost = _ => { seen.Add(SynchronizationContext.Current); return Task.FromResult(true); },
            ConfirmKeyPasted = _ => { seen.Add(SynchronizationContext.Current); return Task.FromResult(true); },
        };
        runner.Progress += (_, _, _) => seen.Add(SynchronizationContext.Current);

        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(window);
        try
        {
            await runner.RunAsync(new SetupRequest(NasType.TrueNas, "nas", 22, "admin", Password), null, default);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        Assert.Equal(11, seen.Count); // two questions and nine progress reports
        Assert.All(seen, context => Assert.Same(window, context));
    }

    /// <summary>Stands in for a window's thread: whatever is posted to it runs with it as the current context.</summary>
    sealed class WindowContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => ThreadPool.QueueUserWorkItem(_ =>
        {
            SetSynchronizationContext(this);
            try { d(state); }
            finally { SetSynchronizationContext(null); }
        });
    }

    /// <summary>A connector that fails at sign-in with one given error.</summary>
    sealed class Throwing(Exception error) : INasConnector
    {
        public Task<INasSession> ConnectAsync(string host, int port, string user, string password,
            IReadOnlyList<string> preferredHostKeyTypes, Func<HostKeyInfo, Task<bool>> acceptHostKey, CancellationToken ct) =>
            Task.FromException<INasSession>(error);
    }
}
