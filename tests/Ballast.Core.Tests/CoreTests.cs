using System.Diagnostics;
using Ballast.Core;
using Xunit;

namespace Ballast.Core.Tests;

static class F
{
    public static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    public static IReadOnlyList<Container> Sample() => AgentOutputParser.ParseList(Read("list-sample.txt")).Containers;
    public static Container Named(string n) => Sample().First(c => c.Name == n);
}

public class ParserTests
{
    [Fact]
    public void ParsesSampleFixtureFromOriginalProject()
    {
        var output = AgentOutputParser.ParseList(F.Read("list-sample.txt"));
        Assert.Equal(1, output.ProtocolVersion);
        Assert.Equal(6, output.Containers.Count);
        var plex = output.Containers.First(c => c.Name == "plex");
        Assert.Equal(DockerState.Running, plex.State);
        Assert.Equal(HealthState.Healthy, plex.Health);
        Assert.True(plex.UsesHostNetwork);
        Assert.Equal(32400, plex.LabelPort);
        Assert.NotNull(plex.StartedAt);
        Assert.Null(plex.FinishedAt);
        var transmission = output.Containers.First(c => c.Name == "transmission");
        Assert.Equal(DockerState.Exited, transmission.State);
    }

    [Fact]
    public void ParsesMinimalFixture() =>
        Assert.NotEmpty(AgentOutputParser.ParseList(F.Read("list-minimal.txt")).Containers);

    [Fact]
    public void AcceptsWindowsLineEndings() =>
        Assert.Equal(6, AgentOutputParser.ParseList(F.Read("list-sample.txt").Replace("\n", "\r\n")).Containers.Count);

    [Fact]
    public void RejectsTruncatedOutput()
    {
        var text = F.Read("list-sample.txt");
        var cut = text[..text.IndexOf("#end", StringComparison.Ordinal)];
        Assert.Throws<AgentParseException>(() => AgentOutputParser.ParseList(cut));
    }

    [Fact]
    public void RejectsUnknownProtocol() =>
        Assert.Throws<AgentParseException>(() => AgentOutputParser.ParseList("#ballast 9\n#end 0\n"));

    [Fact]
    public void DemoDataParses()
    {
        var output = AgentOutputParser.ParseList(DemoContainerSource.ListText());
        Assert.Equal(10, output.Containers.Count);
        Assert.Single(output.Warnings);
    }

    [Fact]
    public void DockerTimestampHandlesNanosecondsAndZero()
    {
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 8, 14, 22, TimeSpan.Zero).AddTicks(1234567), DockerTimestamp.Parse("2026-10-01T08:14:22.123456789Z"));
        Assert.Null(DockerTimestamp.Parse("0001-01-01T00:00:00Z"));
    }
}

public class LogsParserTests
{
    [Fact]
    public void ParseLogsKeepsHashEndInsideLog()
    {
        // Only the last line ends the output, even with Windows line endings and no newline after it.
        var lines = AgentOutputParser.ParseLogs("#ballast 1\r\nfirst\r\n#end 5\r\n#ballast 1\r\nlast\r\n#end 4");
        Assert.Equal(["first", "#end 5", "#ballast 1", "last"], lines.Select(l => l.Text));
    }

    [Theory]
    [InlineData("#ballast 1\none\ntwo\n")]          // connection dropped before the terminator
    [InlineData("#ballast 1\none\n#end 2\n")]       // a line went missing
    [InlineData("#ballast 1\none\n#end 1\nmore\n")] // terminator not last
    [InlineData("one\ntwo\n#end 2\n")]              // no header
    public void ParseLogsRejectsCutOffOutput(string text)
    {
        var e = Assert.Throws<AgentParseException>(() => AgentOutputParser.ParseLogs(text));
        if (text.StartsWith('#')) Assert.Contains("output was cut off", e.Message);
    }

    [Fact]
    public void ParseLogsReadsTimestamps()
    {
        var lines = AgentOutputParser.ParseLogs(
            "#ballast 1\n2026-12-15T08:14:22.123456789Z \u001b[32mready\u001b(B\u001b[m\r\nno time here\n\n#end 3\n");
        Assert.Equal(3, lines.Count);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 8, 14, 22, TimeSpan.Zero).AddTicks(1234567), lines[0].Time);
        Assert.Equal("ready", lines[0].Text);
        Assert.Null(lines[1].Time);
        Assert.Equal("no time here", lines[1].Text);
        Assert.Equal("", lines[2].Text);
    }

    [Fact]
    public void ParseLogsAcceptsAnEmptyLog() => Assert.Empty(AgentOutputParser.ParseLogs("#ballast 1\n#end 0\n"));

    [Fact]
    public async Task DemoLogsAreBelievable()
    {
        var lines = await new DemoContainerSource().LogsAsync("plex");
        Assert.InRange(lines.Count, 30, 60);
        Assert.All(lines, l => Assert.NotNull(l.Time));
        var gone = await Assert.ThrowsAsync<BallastException>(() => new DemoContainerSource().LogsAsync("nope"));
        Assert.StartsWith("no-such-container", gone.Detail);
    }
}

public class ServiceUrlTests
{
    [Fact]
    public void LabelledPortOnHostNetwork()
    {
        var e = ServiceUrlResolver.PrimaryEndpoint(F.Named("plex"), "nas.local");
        Assert.NotNull(e);
        Assert.Equal("http://nas.local:32400/", e!.Url.ToString());
    }

    [Fact]
    public void ExplicitUrlLabelWins()
    {
        var e = ServiceUrlResolver.PrimaryEndpoint(F.Named("jellyfin"), "nas.local");
        Assert.Equal("jellyfin.example.com", e!.Url.Host);
    }

    [Fact]
    public void LoopbackOnlyPortIsNotOffered() =>
        Assert.Null(ServiceUrlResolver.PrimaryEndpoint(F.Named("immich-postgres"), "nas.local"));

    [Fact]
    public void PublishedPortIsUsed() =>
        Assert.Equal(2283, ServiceUrlResolver.PrimaryEndpoint(F.Named("immich-server"), "nas.local")!.HostPort);
}

public class ImageTests
{
    [Theory]
    [InlineData("nginx", "registry-1.docker.io", "library/nginx", "latest")]
    [InlineData("linuxserver/sonarr:4", "registry-1.docker.io", "linuxserver/sonarr", "4")]
    [InlineData("ghcr.io/immich-app/immich-server:release", "ghcr.io", "immich-app/immich-server", "release")]
    [InlineData("lscr.io/linuxserver/radarr:latest", "lscr.io", "linuxserver/radarr", "latest")]
    [InlineData("localhost:5000/me/app:1", "localhost:5000", "me/app", "1")]
    public void ParsesReferences(string raw, string registry, string repo, string tag)
    {
        var r = ImageReference.Parse(raw)!;
        Assert.Equal(registry, r.Registry);
        Assert.Equal(repo, r.Repository);
        Assert.Equal(tag, r.Tag);
    }

    [Fact]
    public void PinnedDigestIsNotChecked() => Assert.Null(ImageReference.Parse("nginx@sha256:abcd"));

    [Theory]
    [InlineData("4.0.20.3014-ls1", "4.0.20.3014")]
    [InlineData("version-4.0.20.3014", "4.0.20.3014")]
    [InlineData("v1.2.3", "1.2.3")]
    public void AppVersionStripsPackaging(string raw, string expected) => Assert.Equal(expected, ImageUpdateResolver.AppVersion(raw));

    [Fact]
    public void UpdateStatuses()
    {
        Assert.Equal(ImageUpdateKind.UpToDate, ImageUpdateResolver.Status(["sha256:a"], new RemoteImage("sha256:a", null), null).Kind);
        Assert.Equal(ImageUpdateKind.NewImage, ImageUpdateResolver.Status(["sha256:a"], new RemoteImage("sha256:b", null), null).Kind);
        Assert.Equal(ImageUpdateKind.Rebuild, ImageUpdateResolver.Status(["sha256:a"], new RemoteImage("sha256:b", "1.2.3-ls9"), "1.2.3-ls8").Kind);
        Assert.Equal(ImageUpdateKind.NewVersion, ImageUpdateResolver.Status(["sha256:a"], new RemoteImage("sha256:b", "1.3.0"), "1.2.3").Kind);
        Assert.Equal(ImageUpdateKind.Unavailable, ImageUpdateResolver.Status([], new RemoteImage("sha256:b", null), null).Kind);
    }

    [Fact]
    public void ParsesBearerChallenge()
    {
        var p = RegistryClient.ChallengeParameters("Bearer realm=\"https://ghcr.io/token\",service=\"ghcr.io\",scope=\"repository:a/b:pull\"");
        Assert.Equal("https://ghcr.io/token", p["realm"]);
        Assert.Equal("repository:a/b:pull", p["scope"]);
    }
}

public class ErrorTests
{
    [Theory]
    [InlineData(255, "ssh: Could not resolve hostname nas: No such host is known.", BallastErrorKind.HostUnreachable)]
    [InlineData(255, "admin@qnap: Permission denied (publickey,password).", BallastErrorKind.SshAuthFailed)]
    [InlineData(255, "Host key verification failed.", BallastErrorKind.HostKeyUnverified)]
    [InlineData(1, "sudo: a password is required", BallastErrorKind.SudoDenied)]
    [InlineData(127, "sh: /usr/local/bin/ballast-agent: not found", BallastErrorKind.AgentMissing)]
    [InlineData(3, "ballast: docker-not-found", BallastErrorKind.DockerNotFound)]
    [InlineData(4, "ballast: docker-unavailable", BallastErrorKind.DockerUnavailable)]
    // What an agent from before `logs` says when asked for it.
    [InlineData(2, "ballast: usage: ballast-agent {list|images|check|version|start|stop|restart <container>}", BallastErrorKind.AgentOutdated)]
    [InlineData(255, "ssh: connect to host 10.0.0.2 port 22: Connection refused", BallastErrorKind.HostUnreachable)]
    public void Classifies(int code, string stderr, BallastErrorKind kind) =>
        Assert.Equal(kind, BallastException.Classify(code, stderr, false).Kind);

    [Fact]
    public void TimeoutWins() => Assert.Equal(BallastErrorKind.TimedOut, BallastException.Classify(-1, "", true).Kind);

    [Theory]
    [InlineData(BallastErrorKind.AgentOutdated)]
    [InlineData(BallastErrorKind.AgentMissing)]
    [InlineData(BallastErrorKind.SudoDenied)]
    public void AgentProblemsPointToSetup(BallastErrorKind kind)
    {
        var hint = new BallastException(kind).Hint;
        Assert.Contains("Set up again", hint);
        Assert.DoesNotContain("deploy.ps1", hint);
    }

    [Fact]
    public void EveryKindHasHelp()
    {
        foreach (var kind in Enum.GetValues<BallastErrorKind>())
        {
            var e = new BallastException(kind, "x");
            Assert.False(string.IsNullOrWhiteSpace(e.Title));
            Assert.False(string.IsNullOrWhiteSpace(e.Hint));
        }
    }
}

public class SshArgumentTests
{
    [Fact]
    public void InstalledModeUsesSudoAndAgentPath()
    {
        var a = SshContainerSource.SshArguments("you@nas", "/usr/local/bin/ballast-agent", "list");
        Assert.Contains("BatchMode=yes", a);
        Assert.Equal(["you@nas", "sudo", "-n", "/usr/local/bin/ballast-agent", "list"], a.TakeLast(5));
    }

    [Fact]
    public void InlineModeForQnapPipesScriptWithoutSudo()
    {
        var a = SshContainerSource.SshArguments("admin@qnap", "/usr/local/bin/ballast-agent", "restart", "plex", mode: AgentMode.Inline, useSudo: false);
        Assert.Equal(["admin@qnap", "sh", "-s", "--", "restart", "plex"], a.TakeLast(6));
        Assert.DoesNotContain("sudo", a);
    }

    [Fact]
    public void InlineWithSudoForTrueNas()
    {
        var a = SshContainerSource.SshArguments("admin@truenas", "/x", "list", mode: AgentMode.Inline, useSudo: true);
        Assert.Equal(["sudo", "-n", "sh", "-s", "--", "list"], a.TakeLast(6));
    }

    // Setup saves ssh://user@host:port off port 22; ssh.exe gets -p and user@host instead,
    // because OpenSSH 9.x rejects a bracketed IPv6 address in the URI form.
    [Theory]
    [InlineData("ssh://admin@[fd00::5]:2222", "2222", "admin@fd00::5")]
    [InlineData("ssh://admin@nas.local:2222", "2222", "admin@nas.local")]
    [InlineData("ssh://first.last%40example.com@nas:2200", "2200", "first.last@example.com@nas")]
    public void UriDestinationBecomesPortAndUserAtHost(string dest, string port, string userAtHost)
    {
        var a = SshContainerSource.SshArguments(dest, "/x", "list", mode: AgentMode.Inline, useSudo: false);
        Assert.Equal(["-p", port, userAtHost, "sh", "-s", "--", "list"], a.TakeLast(7));
        Assert.DoesNotContain(a, s => s.StartsWith("ssh://"));
    }

    [Theory]
    [InlineData("ssh://-oProxyCommand=calc@nas:2222")]
    [InlineData("ssh://admin@-nas:2222")]
    public void UriDestinationCantSmuggleAnOption(string dest) =>
        Assert.Throws<BallastException>(() => SshContainerSource.SshArguments(dest, "/x", "list"));

    [Theory]
    [InlineData("-oProxyCommand=calc", "list", null)]
    [InlineData("nas", "list", "plex; rm -rf /")]
    [InlineData("nas", "list", "$(id)")]
    public void RefusesAnythingThatCouldBeInterpreted(string dest, string sub, string? arg) =>
        Assert.Throws<BallastException>(() => SshContainerSource.SshArguments(dest, "/usr/local/bin/ballast-agent", sub, arg));

    [Fact]
    public void BundledAgentIsEmbedded()
    {
        Assert.StartsWith("#!/bin/sh", BundledAgent.Script());
        Assert.Contains("container-station", BundledAgent.Script());
        Assert.Contains("sudoers", BundledAgent.Installer());
    }

    [Fact]
    public void EveryNasTypeHasAPreset()
    {
        foreach (var t in Enum.GetValues<NasType>()) Assert.Equal(t, NasPreset.For(t).Type);
        var s = new AppSettings();
        NasPreset.For(NasType.Qnap).ApplyTo(s);
        Assert.Equal(AgentMode.Inline, s.AgentMode);
        Assert.False(s.UseSudo);
    }

    [Theory]
    [InlineData("admin@qnap.local", "qnap.local")]
    [InlineData("nas-from-ssh-config", "nas-from-ssh-config")]
    // What setup saves when SSH isn't on port 22: the port belongs to SSH, not to the links.
    [InlineData("ssh://admin@qnap.local:2222", "qnap.local")]
    [InlineData("ssh://admin@192.168.1.20:2222", "192.168.1.20")]
    [InlineData("ssh://admin@[fd00::5]:2222", "[fd00::5]")]
    public void LinksUseTheHostOfTheDestination(string destination, string host) =>
        Assert.Equal(host, new AppSettings { SshDestination = destination }.EffectiveLanHost);
}

public class DowntimeTests
{
    private static Container With(Container c, DockerState state, int restarts = 0) => c with { State = state, RestartCount = restarts };

    [Fact]
    public void DetectsExitCrashLoopAndStart()
    {
        var plex = F.Named("plex");
        var now = DateTimeOffset.Now;
        var before = DowntimeDetector.Snapshot([plex]);
        var exit = DowntimeDetector.Events(before, [With(plex, DockerState.Exited)], new HashSet<string>(), now);
        Assert.Equal(DowntimeKind.Exited, Assert.Single(exit).Kind);

        var crash = DowntimeDetector.Events(before, [With(plex, DockerState.Running, plex.RestartCount + 1)], new HashSet<string>(), now);
        Assert.Equal(DowntimeKind.CrashRestarted, Assert.Single(crash).Kind);

        var stopped = DowntimeDetector.Snapshot([With(plex, DockerState.Exited)]);
        var start = DowntimeDetector.Events(stopped, [plex], new HashSet<string>(), now);
        Assert.Equal(DowntimeKind.Started, Assert.Single(start).Kind);
    }

    [Fact]
    public void NoEventsOnFirstPoll() =>
        Assert.Empty(DowntimeDetector.Events(new Dictionary<string, ContainerSnapshot>(), F.Sample(), new HashSet<string>(), DateTimeOffset.Now));

    [Fact]
    public void HistoryFileRoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ballast-history-{Guid.NewGuid()}.json");
        var store = new FileDowntimeHistoryStore(path);
        store.Append([new DowntimeEvent { ContainerName = "plex", Kind = DowntimeKind.Exited, At = DateTimeOffset.Now, ExitCode = 137, OomKilled = true, Image = "x" }]);
        var loaded = new FileDowntimeHistoryStore(path).Load();
        Assert.Equal("plex", Assert.Single(loaded).ContainerName);
        File.Delete(path);
    }
}

public class StoreTests
{
    private sealed class NoProbe : IServiceProbe
    {
        public Task<Dictionary<string, ProbeOutcome>> ProbeAsync(IReadOnlyDictionary<string, Uri> targets) => Task.FromResult(new Dictionary<string, ProbeOutcome>());
    }

    [Fact]
    public async Task DemoStoreRefreshesAssessesAndFindsUpdates()
    {
        var settings = new AppSettings();
        var store = new ContainerStore(settings, _ => new DemoContainerSource(), new NoProbe(), registry: new DemoImageRegistry(), requiresSshConfiguration: false);
        await store.RefreshAsync();
        Assert.Null(store.LastError);
        Assert.Equal(10, store.Containers.Count);
        Assert.Equal(ServiceStatus.Degraded, store.AssessmentFor(store.Containers.First(c => c.Name == "homeassistant")).Status);
        Assert.Equal(ServiceStatus.Degraded, store.AssessmentFor(store.Containers.First(c => c.Name == "immich-postgres")).Status);
        Assert.True(store.ProblemCount >= 2);
        // The refresh starts an update check in the background; let it finish.
        for (var i = 0; i < 100 && (store.IsCheckingForUpdates || store.LastUpdateCheck is null); i++) await Task.Delay(50);
        Assert.True(store.AvailableUpdateCount >= 2, $"updates: {store.AvailableUpdateCount}");
    }

    [Fact]
    public async Task UnconfiguredStoreSaysSo()
    {
        var store = new ContainerStore(new AppSettings(), _ => new DemoContainerSource());
        await store.RefreshAsync();
        Assert.Equal(BallastErrorKind.NotConfigured, store.LastError?.Kind);
    }

    /// <summary>The demo NAS, except that one container refuses every action.</summary>
    private sealed class RefusingSource(string refused) : IContainerSource
    {
        private readonly DemoContainerSource _demo = new();
        public Task<AgentListOutput> FetchAsync() => _demo.FetchAsync();
        public Task<AgentCheck> CheckAsync() => _demo.CheckAsync();
        public Task<Dictionary<string, ContainerImage>> ImagesAsync() => _demo.ImagesAsync();
        public Task<IReadOnlyList<LogLine>> LogsAsync(string container) => _demo.LogsAsync(container);
        public Task PerformAsync(ContainerAction action, string container) =>
            container == refused ? throw new BallastException(BallastErrorKind.SudoDenied, "no") : _demo.PerformAsync(action, container);
    }

    // A project batch keeps each container's own failure even when another action resets the shared banner.
    [Fact]
    public async Task PerformReturnsItsOwnFailure()
    {
        var refusedId = string.Concat(Enumerable.Repeat("c3", 32)); // the demo's immich-postgres
        var store = new ContainerStore(new AppSettings(), _ => new RefusingSource(refusedId), new NoProbe(), requiresSshConfiguration: false);
        await store.RefreshAsync();
        var postgres = store.Containers.First(c => c.Name == "immich-postgres");
        Assert.Equal(refusedId, postgres.Id);
        var failed = store.PerformAsync(ContainerAction.Restart, postgres);
        Assert.Null(await store.PerformAsync(ContainerAction.Restart, store.Containers.First(c => c.Name == "immich-server")));
        Assert.StartsWith("Restart immich-postgres failed", await failed);
    }

    /// <summary>Two running containers; stopping either takes both down, as a dependent exits when its database goes.</summary>
    private sealed class StackSource : IContainerSource
    {
        public List<Container> Containers = F.Sample().Where(c => c.State == DockerState.Running).Take(2).ToList();
        public Task<AgentListOutput> FetchAsync() => Task.FromResult(new AgentListOutput(1, Containers.ToList(), []));
        public Task<AgentCheck> CheckAsync() => throw new NotSupportedException();
        public Task<Dictionary<string, ContainerImage>> ImagesAsync() => Task.FromResult(new Dictionary<string, ContainerImage>());
        public Task<IReadOnlyList<LogLine>> LogsAsync(string container) => Task.FromResult<IReadOnlyList<LogLine>>([]);
        public Task PerformAsync(ContainerAction action, string container)
        {
            Containers = Containers.Select(c => c with { State = DockerState.Exited, ExitCode = c.Id == container ? 137 : 1 }).ToList();
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingNotifier : IExitNotifier
    {
        public readonly List<DowntimeEvent> Posted = [];
        public void Post(IReadOnlyList<DowntimeEvent> events) => Posted.AddRange(events);
    }

    // A project's "Stop all": the dependent exits (code 1) during the first container's turn, before its own.
    [Fact]
    public async Task BatchStopStampsEveryContainerFirst()
    {
        var source = new StackSource();
        var notifier = new RecordingNotifier();
        var store = new ContainerStore(new AppSettings { NotifyOnUnexpectedExit = true }, _ => source, new NoProbe(),
            notifier: notifier, requiresSshConfiguration: false);
        await store.RefreshAsync();
        Assert.Equal(2, store.Containers.Count);

        Assert.Empty(await store.PerformAllAsync(ContainerAction.Stop, store.Containers));

        Assert.Empty(notifier.Posted);
        Assert.Equal(2, store.History.Count(e => e.Kind == DowntimeKind.Exited));
        Assert.All(store.History, e => Assert.True(e.UserInitiated, $"{e.ContainerName} counted as a crash"));
    }
}

/// <summary>Runs the real NAS agent under sh, with a fake docker, the way each NAS would run it.</summary>
public class AgentScriptTests
{
    private static string Agent => Path.Combine(AppContext.BaseDirectory, "nas", "ballast-agent");

    private static (int Code, string Out, string Err) Run(string fakeDockerDir, params string[] args)
    {
        var psi = new ProcessStartInfo("sh") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add("--");
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PATH"] = fakeDockerDir + ":/usr/bin:/bin";
        using var p = Process.Start(psi)!;
        p.StandardInput.Write(File.ReadAllText(Agent));
        p.StandardInput.Close();
        var o = p.StandardOutput.ReadToEnd();
        var e = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o, e);
    }

    private static string FakeDocker()
    {
        var dir = Directory.CreateTempSubdirectory("fake-docker").FullName;
        var rows = F.Read("list-sample.txt").Split('\n').Where(l => l.StartsWith('"')).ToList();
        File.WriteAllText(Path.Combine(dir, "rows.txt"), string.Join("\n", rows) + "\n");
        File.WriteAllText(Path.Combine(dir, "ids.txt"), string.Join("\n", rows.Select(r => r.Split('\t')[0].Trim('"'))) + "\n");
        File.WriteAllText(Path.Combine(dir, "names.txt"), string.Join("\n", rows.Select(r => r.Split('\t')[0].Trim('"') + " " + r.Split('\t')[1].Trim('"', '/'))) + "\n");
        File.WriteAllText(Path.Combine(dir, "docker"), string.Join("\n",
            "#!/bin/sh",
            "here=$(dirname \"$0\")",
            // A docker that reads stdin would swallow the rest of a piped-in agent; it mustn't get the chance.
            "cat > /dev/null",
            "case \"$1\" in",
            "  version) echo 24.0.2 ;;",
            "  ps) case \"$*\" in *format*) cat \"$here/names.txt\" ;; *) cat \"$here/ids.txt\" ;; esac ;;",
            "  inspect) cat \"$here/rows.txt\" ;;",
            "  start|stop|restart) echo \"$2\" ;;",
            // Flag files: "gone" fails the way docker does for a container removed after the agent resolved it, "empty" prints nothing.
            "  logs) if [ -f \"$here/gone\" ]; then echo \"Error response from daemon: No such container: $2\" >&2; exit 1; fi",
            "        [ -f \"$here/empty\" ] && exit 0",
            // "long": a 5000-byte record with no newline after it; "broken": some log, then docker's error.
            "        if [ -f \"$here/long\" ]; then printf '2026-12-15T08:00:00Z short\\n'; awk 'BEGIN { while (n++ < 5000) printf \"x\" }'; exit 0; fi",
            "        if [ -f \"$here/broken\" ]; then printf '2026-12-15T08:00:00Z fine\\n'; echo 'Error response from daemon: disk on fire' >&2; exit 3; fi",
            "        printf '2026-12-15T08:00:00.000000001Z starting\\n2026-12-15T08:00:01.5Z \\033[32mready\\033[0m\\n2026-12-15T08:00:02Z listening on :8080\\n' ;;",
            "  *) echo \"fake docker: $*\" >&2; exit 1 ;;",
            "esac", ""));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(dir, "docker"), (UnixFileMode)0b111_101_101);
        return dir;
    }

    [Fact]
    public void InlineAgentRestartsAKnownContainer()
    {
        if (OperatingSystem.IsWindows()) return;
        var (code, _, stderr) = Run(FakeDocker(), "restart", "plex");
        Assert.True(code == 0, stderr);
    }

    [Fact]
    public void InlineAgentListsWhatTheParserAccepts()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = FakeDocker();
        var (code, stdout, stderr) = Run(dir, "list");
        Assert.True(code == 0, $"exit {code}: {stderr}\n{stdout}");
        Assert.Equal(6, AgentOutputParser.ParseList(stdout).Containers.Count);
    }

    [Fact]
    public void InlineAgentRejectsBadContainerName()
    {
        if (OperatingSystem.IsWindows()) return;
        var (code, _, stderr) = Run(FakeDocker(), "stop", "../etc");
        Assert.NotEqual(0, code);
        Assert.Contains("ballast:", stderr);
    }

    [Fact]
    public void InlineAgentPrintsLogs()
    {
        if (OperatingSystem.IsWindows()) return;
        var (code, stdout, stderr) = Run(FakeDocker(), "logs", "immich-server");
        Assert.True(code == 0, $"exit {code}: {stderr}\n{stdout}");
        var lines = AgentOutputParser.ParseLogs(stdout);
        Assert.Equal(3, lines.Count);
        Assert.Equal("ready", lines[1].Text);
        Assert.DoesNotContain(lines, l => l.Text.Contains('\u001b'));
        Assert.All(lines, l => Assert.NotNull(l.Time));
    }

    [Fact]
    public void InlineAgentPrintsAnEmptyLog()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = FakeDocker();
        File.WriteAllText(Path.Combine(dir, "empty"), "");
        var (code, stdout, stderr) = Run(dir, "logs", "plex");
        Assert.True(code == 0, $"exit {code}: {stderr}\n{stdout}");
        Assert.Empty(AgentOutputParser.ParseLogs(stdout));
    }

    // --tail limits records, not bytes: a huge record is cut to 2000 while it streams, and the count still matches.
    [Fact]
    public void InlineAgentCutsAHugeLogLine()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = FakeDocker();
        File.WriteAllText(Path.Combine(dir, "long"), "");
        var (code, stdout, stderr) = Run(dir, "logs", "plex");
        Assert.True(code == 0, $"exit {code}: {stderr}
{ stdout}
        ");
        var lines = AgentOutputParser.ParseLogs(stdout);
        Assert.Equal(2, lines.Count);
        Assert.Equal("short", lines[0].Text);
        Assert.Equal(new string('x', 2000), lines[1].Text);
        Assert.DoesNotContain("#status", stdout);
    }

    // Docker's own exit status survives the pipe through cut.
    [Fact]
    public void InlineAgentKeepsDockersFailure()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = FakeDocker();
        File.WriteAllText(Path.Combine(dir, "broken"), "");
        var (code, stdout, stderr) = Run(dir, "logs", "plex");
        Assert.Equal(7, code);
        Assert.Contains("ballast: logs-failed: Error response from daemon: disk on fire", stderr);
        Assert.DoesNotContain("#ballast", stdout);
    }

    [Fact]
    public void InlineAgentSaysGoneWhenDockerLosesTheContainer()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = FakeDocker();
        File.WriteAllText(Path.Combine(dir, "gone"), "");
        var (code, _, stderr) = Run(dir, "logs", "plex");
        Assert.Equal(6, code);
        Assert.Contains("ballast: no-such-container", stderr);
    }

    [Fact]
    public void InlineAgentRefusesLogsForUnknownContainer()
    {
        if (OperatingSystem.IsWindows()) return;
        var (code, stdout, stderr) = Run(FakeDocker(), "logs", "gone-away.1");
        Assert.NotEqual(0, code);
        Assert.Contains("ballast: no-such-container", stderr);
        Assert.DoesNotContain("#ballast", stdout);
    }

    [Fact]
    public void AgentScriptIsValidPosixShell()
    {
        if (OperatingSystem.IsWindows()) return;
        var p = Process.Start(new ProcessStartInfo("sh", ["-n", Agent]) { RedirectStandardError = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}
