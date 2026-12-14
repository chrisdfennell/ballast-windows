// Ballast for Windows — GPL-3.0.
using System.Net;
using System.Net.Sockets;
using Ballast.Core;
using Ballast.Core.Setup;
using Xunit;

namespace Ballast.Core.Tests;

/// <summary>A test that runs the real OpenSSH tools (Windows 10/11 and CI's Ubuntu have them); skipped where they aren't installed.</summary>
public sealed class SshToolsFactAttribute : FactAttribute
{
    static readonly bool Found =
        !ProcessRunner.RunAsync(LocalSsh.Tool("ssh-keygen"), ["-?"], TimeSpan.FromSeconds(10)).GetAwaiter().GetResult().LaunchFailed;

    public SshToolsFactAttribute()
    {
        if (!Found) Skip = "ssh-keygen isn't installed";
    }
}

/// <summary>Every test gets its own temp home folder: nothing here touches the real .ssh.</summary>
public sealed class LocalSshTests : IDisposable
{
    // With a space in it, as a Windows user folder can have.
    readonly string _home = Directory.CreateTempSubdirectory("ballast test ").FullName;

    string SshDir => Path.Combine(_home, ".ssh");
    string Key => Path.Combine(SshDir, "id_ballast");
    string KnownHosts => Path.Combine(SshDir, "known_hosts");

    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch { /* a leftover temp folder is harmless */ }
    }

    static Task<ProcessResult> Real(string tool, IReadOnlyList<string> args) =>
        ProcessRunner.RunAsync(LocalSsh.Tool(tool), args, TimeSpan.FromSeconds(30));

    /// <summary>A fresh key pair, read back the way SSH.NET hands over a host key (type and blob).</summary>
    async Task<HostKeyInfo> NewHostKey(string type = "ed25519", string passphrase = "", string? file = null)
    {
        file ??= Path.Combine(_home, Path.GetRandomFileName());
        var made = await Real("ssh-keygen", ["-q", "-t", type, "-f", file, "-N", passphrase, "-C", "test"]);
        Assert.True(made.ExitCode == 0, made.Stderr);
        var fields = File.ReadAllText(file + ".pub").Split(' ');
        return HostKeyInfo.From(fields[0], Convert.FromBase64String(fields[1]));
    }

    static string Line(string name, HostKeyInfo key) => $"{name} {key.Type} {key.Base64}";

    void WriteKnownHosts(string text)
    {
        Directory.CreateDirectory(SshDir);
        File.WriteAllText(KnownHosts, text);
    }

    /// <summary>The real tools, except ssh-keyscan: that answers with <paramref name="scan"/>, as a NAS would.</summary>
    LocalSsh WithScan(string scan, List<string[]>? calls = null) =>
        WithScan(new ProcessResult(0, scan, "# nas:22 SSH-2.0-OpenSSH_9.6\n", false), calls);

    LocalSsh WithScan(ProcessResult scan, List<string[]>? calls = null) => new(_home)
    {
        RunTool = (tool, args) =>
        {
            calls?.Add([tool, .. args]);
            return tool == "ssh-keyscan" ? Task.FromResult(scan) : Real(tool, args);
        },
    };

    // ---- the key ----

    [SshToolsFact]
    public async Task EnsureKey_CreatesOnceAndReuses()
    {
        var calls = new List<string[]>();
        var ssh = WithScan("", calls);

        var first = await ssh.EnsureKeyAsync(default);
        var privateKey = File.ReadAllText(Key);
        var second = await ssh.EnsureKeyAsync(default);

        Assert.StartsWith("ssh-ed25519 ", first);
        Assert.EndsWith(" ballast", first);
        Assert.Equal(first, second);
        Assert.Equal(first, File.ReadAllText(Key + ".pub").Trim());
        Assert.Equal(privateKey, File.ReadAllText(Key)); // reused, not made again

        // The brief's exact command, with the empty passphrase as its own argument; made only once.
        Assert.Equal(["ssh-keygen", "-q", "-t", "ed25519", "-f", Key, "-N", "", "-C", "ballast"], calls[0]);
        Assert.Single(calls, c => c.Contains("-t"));
    }

    [SshToolsFact]
    public async Task EnsureKey_RebuildsMissingPub()
    {
        var ssh = new LocalSsh(_home);
        var first = await ssh.EnsureKeyAsync(default);
        var privateKey = File.ReadAllText(Key);
        File.Delete(Key + ".pub");

        var second = await ssh.EnsureKeyAsync(default);

        Assert.True(File.Exists(Key + ".pub"));
        Assert.Equal(second, File.ReadAllText(Key + ".pub").Trim());
        Assert.Equal(first, second); // same key, same comment: the NAS sees the line it already has
        Assert.Equal(privateKey, File.ReadAllText(Key));
    }

    [SshToolsFact]
    public async Task EnsureKey_RepairsAPubThatIsEmptyOrFromAnotherKey()
    {
        var ssh = new LocalSsh(_home);
        var first = await ssh.EnsureKeyAsync(default);
        var privateKey = File.ReadAllText(Key);
        var another = await NewHostKey();

        // ssh.exe signs in with the private key, so another key's .pub would put the wrong key on the NAS.
        File.WriteAllText(Key + ".pub", $"{another.Type} {another.Base64} ballast\n");
        Assert.Equal(first, await ssh.EnsureKeyAsync(default));
        Assert.Equal(first, File.ReadAllText(Key + ".pub").Trim());

        File.WriteAllText(Key + ".pub", "");
        Assert.Equal(first, await ssh.EnsureKeyAsync(default));
        Assert.Equal(first, File.ReadAllText(Key + ".pub").Trim());

        // The right key under another comment is left as it is: the NAS may already have that exact line.
        var renamed = first.Replace(" ballast", " my-pc");
        File.WriteAllText(Key + ".pub", renamed + "\n");
        Assert.Equal(renamed, await ssh.EnsureKeyAsync(default));
        Assert.Equal(renamed + "\n", File.ReadAllText(Key + ".pub"));

        Assert.Equal(privateKey, File.ReadAllText(Key));
    }

    [SshToolsFact]
    public async Task EnsureKey_RefusesAKeyWithAPassphrase()
    {
        Directory.CreateDirectory(SshDir);
        await NewHostKey(passphrase: "secret", file: Key);
        var privateKey = File.ReadAllText(Key);
        var ssh = new LocalSsh(_home);

        var withPub = await Assert.ThrowsAsync<SetupException>(() => ssh.EnsureKeyAsync(default));
        File.Delete(Key + ".pub");
        var withoutPub = await Assert.ThrowsAsync<SetupException>(() => ssh.EnsureKeyAsync(default));

        Assert.Equal(SetupErrorKind.KeyHasPassphrase, withPub.Kind);
        Assert.Equal(SetupErrorKind.KeyHasPassphrase, withoutPub.Kind);
        Assert.Contains("passphrase", withPub.Message);
        Assert.Contains("id_ballast", withPub.Message);
        Assert.Contains("passphrase", withPub.Details);
        Assert.Equal(privateKey, File.ReadAllText(Key)); // somebody's own key: left alone
        Assert.False(File.Exists(Key + ".pub"));
    }

    [SshToolsFact]
    public async Task EnsureKey_UnreadableKeyIsNotCalledAPassphrase()
    {
        Directory.CreateDirectory(SshDir);
        File.WriteAllText(Key, "not a key\n");

        var e = await Assert.ThrowsAsync<SetupException>(() => new LocalSsh(_home).EnsureKeyAsync(default));

        Assert.Equal(SetupErrorKind.Other, e.Kind);
        Assert.Equal("not a key\n", File.ReadAllText(Key));
    }

    [Fact]
    public async Task EnsureKey_ToolThatPrintsNoKey_IsAnError()
    {
        var ssh = new LocalSsh(_home) { RunTool = (_, _) => Task.FromResult(new ProcessResult(0, "", "", false)) };

        var e = await Assert.ThrowsAsync<SetupException>(() => ssh.EnsureKeyAsync(default));

        Assert.Equal(SetupErrorKind.Other, e.Kind);
        Assert.False(File.Exists(Key + ".pub"));
    }

    [Fact]
    public async Task Canceled_DoesNothing()
    {
        var canceled = new CancellationToken(canceled: true);
        var key = HostKeyInfo.From("ssh-ed25519", [1, 2, 3]);

        var ran = 0;
        var ssh = new LocalSsh(_home) { RunTool = (_, _) => { ran++; return Task.FromResult(new ProcessResult(0, "", "", false)); } };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ssh.EnsureKeyAsync(canceled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ssh.TrustHostAsync("nas", 22, key, canceled));

        Assert.Equal(0, ran); // no tool is even started
        Assert.False(File.Exists(Key));
        Assert.False(File.Exists(KnownHosts));
    }

    [Fact]
    public async Task MissingTool_SaysSo()
    {
        var ssh = new LocalSsh(_home)
        {
            RunTool = (tool, _) => Task.FromResult(new ProcessResult(-1, "", $"could not launch {tool}", false, LaunchFailed: true)),
        };

        var e = await Assert.ThrowsAsync<SetupException>(() => ssh.EnsureKeyAsync(default));

        Assert.Equal(SetupErrorKind.Other, e.Kind);
        Assert.Contains("OpenSSH", e.Message);
    }

    // ---- known_hosts names ----

    [Theory]
    [InlineData("nas", 22, "nas")]
    [InlineData("10.0.0.5", 2222, "[10.0.0.5]:2222")]
    [InlineData("fe80::1%eth0", 22, "fe80::1%eth0")]
    [InlineData("NAS.Local", 22, "nas.local")] // ssh looks hosts up in lowercase
    [InlineData("NAS.Local", 2222, "[nas.local]:2222")]
    public void KnownHostsName_IsHostOrBracketedHostAndPort(string host, int port, string expected) =>
        Assert.Equal(expected, LocalSsh.KnownHostsName(host, port));

    [Theory]
    [InlineData("", 22)]
    [InlineData("-oProxyCommand=x", 22)]
    [InlineData("-4", 22)]               // would be an option to ssh-keyscan
    [InlineData("a b", 22)]
    [InlineData("*", 22)]                // a known_hosts pattern: this key for every host
    [InlineData("nas,10.0.0.5", 22)]
    [InlineData("nas\n*", 22)]
    [InlineData("nas\n", 22)]
    [InlineData("[nas]:2222", 22)]
    [InlineData("nas", 0)]
    [InlineData("nas", 65536)]
    public void KnownHostsName_RefusesWhatIsNotAnAddress(string host, int port)
    {
        var e = Assert.Throws<SetupException>(() => LocalSsh.KnownHostsName(host, port));
        Assert.Equal(SetupErrorKind.BadInput, e.Kind);
    }

    // ---- is this host known? ----

    [SshToolsFact]
    public async Task CheckHost_UnknownMatchesChanged()
    {
        var ssh = new LocalSsh(_home);
        var known = await NewHostKey();
        var other = await NewHostKey();

        Assert.Equal(HostKeyStatus.Unknown, await ssh.CheckHostAsync("nas", 22, known, default)); // no known_hosts yet

        WriteKnownHosts(Line("nas", known) + "\n" + Line("[nas]:2222", known) + "\n");

        Assert.Equal(HostKeyStatus.Matches, await ssh.CheckHostAsync("nas", 22, known, default));
        Assert.Equal(HostKeyStatus.Matches, await ssh.CheckHostAsync("NAS", 22, known, default));
        Assert.Equal(HostKeyStatus.Changed, await ssh.CheckHostAsync("nas", 22, other, default));
        Assert.Equal(HostKeyStatus.Unknown, await ssh.CheckHostAsync("other", 22, known, default));

        Assert.Equal(HostKeyStatus.Matches, await ssh.CheckHostAsync("nas", 2222, known, default));
        Assert.Equal(HostKeyStatus.Changed, await ssh.CheckHostAsync("nas", 2222, other, default));
        Assert.Equal(HostKeyStatus.Unknown, await ssh.CheckHostAsync("other", 2222, known, default));
        Assert.Equal(HostKeyStatus.Unknown, await ssh.CheckHostAsync("nas", 2200, known, default));
    }

    [SshToolsFact]
    public async Task CheckHost_MatchesAnyListedKey_WhateverNameSshNetGivesTheType()
    {
        var ssh = new LocalSsh(_home);
        var ed = await NewHostKey();
        var ecdsa = await NewHostKey("ecdsa");
        WriteKnownHosts(Line("nas", ecdsa) + "\n" + Line("nas", ed) + "\n");

        Assert.Equal(HostKeyStatus.Matches, await ssh.CheckHostAsync("nas", 22, ed, default));
        // SSH.NET can name a key by its signature algorithm (rsa-sha2-512 for an ssh-rsa key): the key data decides.
        Assert.Equal(HostKeyStatus.Matches, await ssh.CheckHostAsync("nas", 22, ed with { Type = "some-signature-name" }, default));
    }

    [SshToolsFact]
    public async Task CheckHost_ReadsHashedEntries()
    {
        var ssh = new LocalSsh(_home);
        var known = await NewHostKey();
        var other = await NewHostKey();
        WriteKnownHosts(Line("nas", known) + "\n" + Line("[nas]:2222", known) + "\n");
        var hashed = await Real("ssh-keygen", ["-H", "-f", KnownHosts]);
        Assert.True(hashed.ExitCode == 0, hashed.Stderr);
        Assert.DoesNotContain("nas", File.ReadAllText(KnownHosts));

        Assert.Equal(HostKeyStatus.Matches, await ssh.CheckHostAsync("nas", 22, known, default));
        Assert.Equal(HostKeyStatus.Changed, await ssh.CheckHostAsync("nas", 2222, other, default));
        Assert.Equal(HostKeyStatus.Unknown, await ssh.CheckHostAsync("other", 22, known, default));
    }

    [SshToolsFact]
    public async Task CheckHost_CertificateAuthorityLineIsNotAHostKey()
    {
        var ssh = new LocalSsh(_home);
        var authority = await NewHostKey();
        var seen = await NewHostKey();
        WriteKnownHosts(Line("@cert-authority nas", authority) + "\n");

        Assert.Equal(HostKeyStatus.Unknown, await ssh.CheckHostAsync("nas", 22, seen, default));
    }

    [SshToolsFact]
    public async Task KnownKeyTypes_AreTheHostsOwn_InFileOrder_EachOnce()
    {
        var ssh = new LocalSsh(_home);
        var ed = await NewHostKey();
        var ecdsa = await NewHostKey("ecdsa");
        var olderEcdsa = await NewHostKey("ecdsa");
        string[] both = ["ssh-ed25519", "ecdsa-sha2-nistp256"]; // the file's order, which isn't the alphabet's

        Assert.Empty(await ssh.KnownKeyTypesAsync("nas", 22, default)); // no known_hosts yet

        WriteKnownHosts(string.Join("\n",
            Line("other", ecdsa),
            Line("nas", ed),
            Line("nas", ecdsa),
            Line("nas", olderEcdsa),
            Line("[nas]:2222", ecdsa),
            Line("@cert-authority [nas]:2222", ed)) + "\n");
        await Check();

        var hashed = await Real("ssh-keygen", ["-H", "-f", KnownHosts]);
        Assert.True(hashed.ExitCode == 0, hashed.Stderr);
        Assert.DoesNotContain("\nnas ", File.ReadAllText(KnownHosts));
        await Check();

        async Task Check()
        {
            Assert.Equal(both, await ssh.KnownKeyTypesAsync("nas", 22, default));
            Assert.Equal(both, await ssh.KnownKeyTypesAsync("NAS", 22, default));
            Assert.Equal(["ecdsa-sha2-nistp256"], await ssh.KnownKeyTypesAsync("nas", 2222, default)); // not the authority's type
            Assert.Empty(await ssh.KnownKeyTypesAsync("nobody", 22, default));
            Assert.Empty(await ssh.KnownKeyTypesAsync("nas", 2200, default));
        }
    }

    [Fact]
    public async Task CheckHost_KnownHostsThatCannotBeRead_IsAnError_NotUnknown()
    {
        WriteKnownHosts("nas ssh-ed25519 AAAA\n");
        var ssh = new LocalSsh(_home)
        {
            RunTool = (_, _) => Task.FromResult(new ProcessResult(255, "", "hostkeys_foreach failed: Permission denied", false)),
        };
        var seen = HostKeyInfo.From("ssh-ed25519", [1, 2, 3]);

        var check = await Assert.ThrowsAsync<SetupException>(() => ssh.CheckHostAsync("nas", 22, seen, default));
        var trust = await Assert.ThrowsAsync<SetupException>(() => ssh.TrustHostAsync("nas", 22, seen, default));

        Assert.Equal(SetupErrorKind.Other, check.Kind);
        Assert.Contains("Permission denied", check.Details);
        Assert.Equal(SetupErrorKind.Other, trust.Kind);
        Assert.Equal("nas ssh-ed25519 AAAA\n", File.ReadAllText(KnownHosts));
    }

    [SshToolsFact]
    public async Task Fingerprint_MatchesSshKeygen()
    {
        var pub = await new LocalSsh(_home).EnsureKeyAsync(default);
        var fields = pub.Split(' ');

        var info = HostKeyInfo.From(fields[0], Convert.FromBase64String(fields[1]));

        var listed = await Real("ssh-keygen", ["-lf", Key + ".pub"]); // "256 SHA256:… ballast (ED25519)"
        Assert.Equal(listed.Stdout.Split(' ')[1], info.Sha256Fingerprint);
        Assert.StartsWith("SHA256:", info.Sha256Fingerprint);
        Assert.DoesNotContain("=", info.Sha256Fingerprint);
        Assert.Equal("ssh-ed25519", info.Type);
        Assert.Equal(fields[1], info.Base64);
    }

    // ---- trusting a host ----

    [SshToolsFact]
    public async Task TrustHost_AddsOnlyTheSeenKey_Once()
    {
        var ed = await NewHostKey();
        var ecdsa = await NewHostKey("ecdsa");
        var someoneElse = await NewHostKey();
        WriteKnownHosts(Line("other", someoneElse)); // no newline at the end, as a hand-edited file can have
        var calls = new List<string[]>();
        // Windows line endings, a second key type, and the seen key twice (a host with an IPv4 and an IPv6 address is scanned on both).
        var ssh = WithScan($"{Line("nas", ecdsa)}\r\n{Line("nas", ed)}\r\n{Line("nas", ed)}\r\n", calls);

        // Whatever SSH.NET calls the key's type, the line gets the name the scan gave it.
        await ssh.TrustHostAsync("nas", 22, ed with { Type = "some-signature-name" }, default);

        // Only the key that was seen at sign-in: nobody checked the scan's other keys.
        var expected = $"{Line("other", someoneElse)}\n{Line("nas", ed)}\n";
        Assert.Equal(expected, File.ReadAllText(KnownHosts));
        Assert.Contains(calls, c => c.SequenceEqual(["ssh-keyscan", "-p", "22", "-T", "5", "nas"]));
        Assert.Equal(HostKeyStatus.Matches, await ssh.CheckHostAsync("nas", 22, ed, default));

        await ssh.TrustHostAsync("nas", 22, ed, default); // again: already trusted, so nothing to add or to scan
        Assert.Equal(expected, File.ReadAllText(KnownHosts));
        Assert.Single(calls, c => c[0] == "ssh-keyscan");
    }

    [SshToolsFact]
    public async Task TrustHost_OtherPort_WritesBracketedName_AndMakesTheFolder()
    {
        var ed = await NewHostKey();
        var calls = new List<string[]>();
        var ssh = WithScan(Line("NAS.lan", ed) + "\n", calls); // whatever name the scan printed, ours is written
        Assert.False(Directory.Exists(SshDir));

        await ssh.TrustHostAsync("NAS.lan", 2222, ed, default);

        Assert.Equal(Line("[nas.lan]:2222", ed) + "\n", File.ReadAllText(KnownHosts));
        Assert.Contains(calls, c => c.SequenceEqual(["ssh-keyscan", "-p", "2222", "-T", "5", "NAS.lan"]));
        Assert.Equal(HostKeyStatus.Matches, await ssh.CheckHostAsync("nas.lan", 2222, ed, default));
        Assert.Equal(HostKeyStatus.Unknown, await ssh.CheckHostAsync("nas.lan", 22, ed, default));
    }

    [SshToolsFact]
    public async Task TrustHost_ScanWithoutTheSeenKey_AddsNothing()
    {
        var seen = await NewHostKey();
        var scanned = await NewHostKey();
        var ssh = WithScan(Line("nas", scanned) + "\n");

        var e = await Assert.ThrowsAsync<SetupException>(() => ssh.TrustHostAsync("nas", 22, seen, default));

        Assert.Equal(SetupErrorKind.HostKeyMismatch, e.Kind);
        Assert.Contains("nas", e.Message);
        Assert.False(File.Exists(KnownHosts));
    }

    [SshToolsFact]
    public async Task TrustHost_ChangedHost_AddsNothingAndDoesNotScan()
    {
        var old = await NewHostKey();
        var seen = await NewHostKey();
        WriteKnownHosts(Line("nas", old) + "\n");
        var calls = new List<string[]>();
        var ssh = WithScan(Line("nas", seen) + "\n", calls);

        var e = await Assert.ThrowsAsync<SetupException>(() => ssh.TrustHostAsync("nas", 22, seen, default));

        Assert.Equal(SetupErrorKind.HostKeyChanged, e.Kind);
        Assert.StartsWith("This isn't the NAS this PC knew as nas", e.Message);
        Assert.Equal(Line("nas", old) + "\n", File.ReadAllText(KnownHosts));
        Assert.DoesNotContain(calls, c => c[0] == "ssh-keyscan");
    }

    [Theory]
    [InlineData(1, false, "", "write (nas): Connection refused")] // nothing listening
    [InlineData(-1, true, "", "")]                                 // ssh-keyscan had to be stopped
    [InlineData(1, false, "nas ssh-rsa AAAAsomeOtherKey\n", "")]   // cut short: some keys, not the seen one
    [InlineData(0, false, "", "")]                                 // an older ssh-keyscan: no keys, exit 0
    public async Task TrustHost_ScanThatGotNoAnswer_SaysSo_AddsNothing(int exitCode, bool timedOut, string stdout, string stderr)
    {
        var seen = HostKeyInfo.From("ssh-ed25519", [1, 2, 3]);
        var ssh = WithScan(new ProcessResult(exitCode, stdout, stderr, timedOut));

        var e = await Assert.ThrowsAsync<SetupException>(() => ssh.TrustHostAsync("nas", 2222, seen, default));

        Assert.Equal(SetupErrorKind.Unreachable, e.Kind);
        Assert.Equal("Couldn't read nas's fingerprint (no answer on port 2222).", e.Message);
        Assert.False(string.IsNullOrWhiteSpace(e.Details)); // "Show details" is never an empty box
        Assert.Contains(stderr, e.Details);
        if (timedOut) Assert.Contains("didn't finish in time", e.Details);
        Assert.False(File.Exists(KnownHosts));
    }

    [Fact]
    public async Task TrustHost_ScanCutShort_StillTrustsTheSeenKeyItGot()
    {
        var seen = HostKeyInfo.From("ssh-ed25519", [1, 2, 3]);
        var ssh = WithScan(new ProcessResult(-1, Line("nas", seen) + "\n", "", TimedOut: true));

        await ssh.TrustHostAsync("nas", 22, seen, default);

        Assert.Equal(Line("nas", seen) + "\n", File.ReadAllText(KnownHosts));
    }

    [SshToolsFact]
    public async Task TrustHost_RealKeyscan_NothingAnswers_AddsNothing()
    {
        // A port nothing listens on: taken, read, and given back.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var seen = await NewHostKey();

        var e = await Assert.ThrowsAsync<SetupException>(() => new LocalSsh(_home).TrustHostAsync("127.0.0.1", port, seen, default));

        Assert.Equal(SetupErrorKind.Unreachable, e.Kind);
        Assert.Equal($"Couldn't read 127.0.0.1's fingerprint (no answer on port {port}).", e.Message);
        Assert.DoesNotContain("usage", e.Details); // ssh-keyscan took the arguments and tried the port
        Assert.False(File.Exists(KnownHosts));
    }
}
