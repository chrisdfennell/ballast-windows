// Ballast for Windows — GPL-3.0.
using System.Net.Sockets;
using Ballast.Core;
using Ballast.Core.Setup;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;
using Xunit;

namespace Ballast.Core.Tests;

/// <summary>
/// What can be checked with no NAS to sign in to: how SSH.NET's errors become setup's plain
/// sentences, and how a sign-in is put together. The error texts used here are the ones
/// SSH.NET 2026.0.1 gave when it was run against a test server.
/// </summary>
public class SshNetConnectorTests
{
    static SetupException Map(Exception e) => SshNetConnector.Map(e, "qnap.local");

    // ---- errors ----

    [Theory]
    [InlineData(SocketError.HostNotFound)]
    [InlineData(SocketError.TimedOut)]
    [InlineData(SocketError.HostUnreachable)]
    [InlineData(SocketError.NetworkUnreachable)]
    public void NoAnswer_IsUnreachable(SocketError error)
    {
        var e = Map(new SocketException((int)error));

        Assert.Equal(SetupErrorKind.Unreachable, e.Kind);
        Assert.Equal("Can't reach qnap.local. Check the address, and that this PC is on the same network.", e.Message);
        Assert.StartsWith("SocketException: ", e.Details);
    }

    [Fact]
    public void ConnectTimeout_IsUnreachable()
    {
        var e = Map(new SshOperationTimeoutException("Connection has timed out."));

        Assert.Equal(SetupErrorKind.Unreachable, e.Kind);
        Assert.Contains("qnap.local", e.Message);
    }

    [Fact]
    public void RefusedPort_IsSshOff()
    {
        var e = Map(new SocketException((int)SocketError.ConnectionRefused));

        Assert.Equal(SetupErrorKind.SshOff, e.Kind);
        Assert.Equal("qnap.local answered, but SSH is off. Turn it on (page 3) and try again.", e.Message);
    }

    [Theory]
    [InlineData("Permission denied (password).")]
    [InlineData("Permission denied (keyboard-interactive).")]
    public void RefusedPassword_IsWrongPassword(string said)
    {
        var e = Map(new SshAuthenticationException(said));

        Assert.Equal(SetupErrorKind.WrongPassword, e.Kind);
        Assert.Equal("The NAS said no to that user name and password.", e.Message);
        Assert.Contains(said, e.Details);
    }

    [Fact]
    public void NoPasswordSignInOffered_IsNotAllowed()
    {
        // A NAS that only takes keys for this account, as TrueNAS does until SSH password login is turned on for the user.
        var e = Map(new SshAuthenticationException("No suitable authentication method found to complete authentication (publickey)."));

        Assert.Equal(SetupErrorKind.SshNotAllowed, e.Kind);
        Assert.Contains("qnap.local", e.Message);
        Assert.DoesNotContain("QTS", e.Message); // the runner puts in where this NAS allows it
        Assert.Contains("(publickey)", e.Details);
    }

    [Theory]
    [InlineData(DisconnectReason.NoMoreAuthenticationMethodsAvailable, "The connection was closed by the server: No more user authentication methods available.")]
    [InlineData(DisconnectReason.ProtocolError, "The connection was closed by the server: Too many authentication failures (ProtocolError).")]
    public void DisconnectedWhileSigningIn_IsNotAllowed(DisconnectReason reason, string said)
    {
        var e = Map(new SshConnectionException(said, reason));

        Assert.Equal(SetupErrorKind.SshNotAllowed, e.Kind);
        Assert.StartsWith("SSH sign-in with a password isn't allowed for this account on qnap.local", e.Message);
        Assert.Contains(said, e.Details);
    }

    [Theory]
    [InlineData(DisconnectReason.ConnectionLost, "An established connection was aborted by the server.")]
    [InlineData(DisconnectReason.ProtocolError, "Server response does not contain SSH protocol identification.")]
    [InlineData(DisconnectReason.KeyExchangeFailed, "Key exchange negotiation failed.")]
    public void AnotherDisconnect_IsOther(DisconnectReason reason, string said)
    {
        var e = Map(new SshConnectionException(said, reason));

        Assert.Equal(SetupErrorKind.Other, e.Kind);
        Assert.Contains("qnap.local", e.Message);
        Assert.Equal($"SshConnectionException: {said}", e.Details);
    }

    [Fact]
    public void Canceled_IsCanceled()
    {
        Assert.Equal(SetupErrorKind.Canceled, Map(new OperationCanceledException()).Kind);
        Assert.Equal(SetupErrorKind.Canceled, Map(new TaskCanceledException()).Kind); // what a canceled command throws
    }

    [Fact]
    public void AnythingElse_IsOtherWithTypeAndMessage()
    {
        var e = Map(new InvalidOperationException("boom"));

        Assert.Equal(SetupErrorKind.Other, e.Kind);
        Assert.Contains("qnap.local", e.Message);
        Assert.Equal("InvalidOperationException: boom", e.Details);
    }

    [Fact]
    public void ASetupError_StaysAsItIs()
    {
        var known = new SetupException(SetupErrorKind.HostKeyChanged, "This isn't the NAS this PC knew.");

        Assert.Same(known, Map(known));
    }

    // ---- which host key the NAS is asked for ----

    static readonly string[] Available =
        ["ssh-ed25519-cert-v01@openssh.com", "ssh-ed25519", "ecdsa-sha2-nistp256", "rsa-sha2-512", "rsa-sha2-256", "ssh-rsa"];

    [Fact]
    public void NoKnownKey_KeepsSshNetsOrder() =>
        Assert.Equal(Available, SshNetConnector.OrderHostKeyAlgorithms(Available, []));

    [Fact]
    public void KnownKeyTypes_ComeFirst_InKnownHostsOrder() =>
        Assert.Equal(
            new[] { "ecdsa-sha2-nistp256", "ssh-ed25519", "ssh-ed25519-cert-v01@openssh.com", "rsa-sha2-512", "rsa-sha2-256", "ssh-rsa" },
            SshNetConnector.OrderHostKeyAlgorithms(Available, ["ecdsa-sha2-nistp256", "ssh-ed25519"]));

    [Fact]
    public void KnownRsaKey_MeansEveryRsaSignature() =>
        // known_hosts says ssh-rsa for the key; SSH.NET names it by the signature it agrees on with the NAS.
        Assert.Equal(
            new[] { "rsa-sha2-512", "rsa-sha2-256", "ssh-rsa", "ssh-ed25519-cert-v01@openssh.com", "ssh-ed25519", "ecdsa-sha2-nistp256" },
            SshNetConnector.OrderHostKeyAlgorithms(Available, ["ssh-rsa"]));

    [Fact]
    public void ATypeSshNetDoesNotHave_IsLeftOut_AndNothingIsDoubled() =>
        Assert.Equal(
            new[] { "ssh-ed25519", "ssh-ed25519-cert-v01@openssh.com", "ecdsa-sha2-nistp256", "rsa-sha2-512", "rsa-sha2-256", "ssh-rsa" },
            SshNetConnector.OrderHostKeyAlgorithms(Available, ["ssh-dss", "ssh-ed25519", "ssh-ed25519"]));

    // ---- the sign-in SSH.NET is given ----

    [Fact]
    public void SignIn_AsksForTheKnownKeyFirst_AndGivesUpAfterTenSeconds()
    {
        var standard = new ConnectionInfo("nas", "admin", new NoneAuthenticationMethod("admin")).HostKeyAlgorithms.Keys.ToList();

        var info = SshNetConnector.NewConnectionInfo("nas", 2222, "admin", ["ssh-rsa"], new NoneAuthenticationMethod("admin"));

        Assert.Equal(("nas", 2222, "admin"), (info.Host, info.Port, info.Username));
        Assert.Equal(TimeSpan.FromSeconds(10), info.Timeout);
        var asked = info.HostKeyAlgorithms.Keys.ToList();
        Assert.Equal(new[] { "rsa-sha2-512", "rsa-sha2-256", "ssh-rsa" }, asked.Take(3));
        Assert.Equal(standard.Order(), asked.Order()); // moved, none dropped or added
        Assert.All(asked, name => Assert.NotNull(info.HostKeyAlgorithms[name]));
    }

    [Fact]
    public void SignIn_WithNoKnownKey_LeavesSshNetsOrder()
    {
        var standard = new ConnectionInfo("nas", "admin", new NoneAuthenticationMethod("admin")).HostKeyAlgorithms.Keys.ToList();

        var info = SshNetConnector.NewConnectionInfo("nas", 22, "admin", [], new NoneAuthenticationMethod("admin"));

        Assert.Equal(standard, info.HostKeyAlgorithms.Keys);
        Assert.Contains("ssh-ed25519", standard); // the names known_hosts uses are the names SSH.NET uses
        Assert.Contains("ecdsa-sha2-nistp256", standard);
        Assert.Contains("ssh-rsa", standard);
    }

    // ---- a command with nothing on standard input ----

    [Fact]
    public void NoInput_IsLeftToTheShell() =>
        // SSH.NET can't close an input it sent nothing on, so the shell gives the command an empty one.
        Assert.Equal("{ sudo -n true\n} </dev/null", SshNetConnector.WithNoInput("sudo -n true"));

    [Fact]
    public async Task NoInput_TheCommandReadsNothing_AndKeepsItsExitCode()
    {
        if (OperatingSystem.IsWindows()) return; // needs /bin/sh; CI runs it on Linux

        // Two lines, a comment and an exit: whatever the command is, it all runs with the empty input.
        var result = await ProcessRunner.RunAsync("/bin/sh", ["-c", SshNetConnector.WithNoInput("cat\ncat; echo done # said so\nexit 3")],
            TimeSpan.FromSeconds(10), "this must not be read\n");

        Assert.Equal((3, "done\n", ""), (result.ExitCode, result.Stdout, result.Stderr));
    }

    [Fact]
    public void ThePassword_IsOfferedBothWays()
    {
        // QNAP and some others only take a password as an answer to a question (keyboard-interactive).
        var methods = SshNetConnector.PasswordMethods("admin", "pw");

        Assert.Equal(new[] { "password", "keyboard-interactive" }, methods.Select(m => m.Name));
        Assert.All(methods, m => Assert.Equal("admin", m.Username));
    }
}
