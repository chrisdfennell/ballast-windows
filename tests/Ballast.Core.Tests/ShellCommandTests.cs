using Ballast.Core;
using Xunit;

namespace Ballast.Core.Tests;

public class ShellCommandTests
{
    private const string Ssh = @"C:\Windows\System32\OpenSSH\ssh.exe";
    private const string Wt = @"C:\Users\me\AppData\Local\Microsoft\WindowsApps\wt.exe";
    private const string ShellPick = "'command -v bash >/dev/null 2>&1 && exec bash || exec sh'";

    private static (string FileName, List<string> Arguments) Build(
        string destination = "you@nas", bool useSudo = false, string dockerPath = "/usr/bin/docker",
        string container = "plex", string? windowsTerminal = null, IReadOnlyList<string>? identityFiles = null) =>
        ShellCommand.Build(Ssh, destination, identityFiles ?? [], useSudo, dockerPath, container, windowsTerminal);

    [Fact]
    public void ShellUsesTtyNotBatchMode()
    {
        var (file, args) = Build(identityFiles: [@"C:\Users\me\.ssh\id_ballast"]);
        Assert.Equal(Ssh, file);
        Assert.Contains("-t", args);
        Assert.DoesNotContain("-T", args);
        Assert.DoesNotContain("BatchMode=yes", args);
        Assert.Contains(@"IdentityFile=C:\Users\me\.ssh\id_ballast", args);
        Assert.Equal(["you@nas", "/usr/bin/docker", "exec", "-it", "plex", "sh", "-c", ShellPick], args.TakeLast(8));
    }

    [Fact]
    public void ShellAddsSudoWhenAsked()
    {
        var (_, args) = Build(useSudo: true);
        // No -n: the user is at a terminal and may have to type the sudo password.
        Assert.Equal(["you@nas", "sudo", "/usr/bin/docker", "exec"], args.SkipWhile(a => a != "you@nas").Take(4));
        Assert.DoesNotContain("-n", args);
        Assert.DoesNotContain("sudo", Build(useSudo: false).Arguments);
    }

    [Fact]
    public void ShellKeepsSshPort()
    {
        var (_, args) = Build(destination: "ssh://u@h:2222");
        Assert.Equal(["-p", "2222", "u@h", "/usr/bin/docker"], args.SkipWhile(a => a != "-p").Take(4));
        Assert.DoesNotContain(args, a => a.StartsWith("ssh://"));
    }

    [Theory]
    [InlineData("/bin/docker;rm")]
    [InlineData("docker")]
    [InlineData("")]
    [InlineData("/usr/bin/docker $(id)")]
    public void ShellRejectsUnsafeDockerPath(string dockerPath)
    {
        var e = Assert.Throws<BallastException>(() => Build(dockerPath: dockerPath));
        Assert.Equal(BallastErrorKind.NotConfigured, e.Kind);
    }

    [Theory]
    [InlineData("plex; rm -rf /")]
    [InlineData("$(id)")]
    [InlineData("-it")]
    [InlineData("")]
    public void ShellRejectsUnsafeContainer(string container)
    {
        var e = Assert.Throws<BallastException>(() => Build(container: container));
        Assert.Equal(BallastErrorKind.NotConfigured, e.Kind);
    }

    [Fact]
    public void ShellAcceptsAFullContainerId()
    {
        var id = new string('a', 32) + new string('0', 32);
        Assert.Equal(id, Build(container: id).Arguments[^4]);
    }

    [Fact]
    public void ShellWrapsInWindowsTerminal()
    {
        var plain = Build().Arguments;
        var (file, args) = Build(windowsTerminal: Wt);
        Assert.Equal(Wt, file);
        Assert.Equal(["new-tab", "--title", "plex", "--", Ssh, .. plain], args);
    }

    // No Windows Terminal: cmd runs ssh and waits for a key only when it failed, so the error stays readable.
    [Fact]
    public void PlainSshKeepsItsWindowOpenOnFailure()
    {
        var (file, args) = Build(identityFiles: [@"C:\Users\Jo Smith\.ssh\id_ballast"]);
        Assert.Equal(
            $"""/s /c ""{Ssh}" "-t" "-o" "IdentityFile=C:\Users\Jo Smith\.ssh\id_ballast" "you@nas" "/usr/bin/docker" "exec" "-it" "plex" "sh" "-c" "{ShellPick}" || pause" """.TrimEnd(),
            ShellCommand.KeepOpenCommandLine(file, args));
    }

    [Fact]
    public void PlainSshDoublesABackslashBeforeAClosingQuote() =>
        Assert.Equal("""/s /c ""ssh" "C:\keys\\" || pause" """.TrimEnd(), ShellCommand.KeepOpenCommandLine("ssh", [@"C:\keys\"]));

    // cmd expands %VAR% and ends a quote at " even inside quotes: those go to ssh without the wrapper.
    [Theory]
    [InlineData(@"C:\Users\100%me\.ssh\id_ballast")]
    [InlineData("a\"b")]
    public void PlainSshSkipsTheWrapperForWhatCmdWouldMangle(string identity) =>
        Assert.Null(ShellCommand.KeepOpenCommandLine(Ssh, ["-o", $"IdentityFile={identity}"]));
}
