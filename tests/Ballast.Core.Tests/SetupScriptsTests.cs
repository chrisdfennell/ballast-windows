// Ballast for Windows — GPL-3.0.
using Ballast.Core;
using Ballast.Core.Setup;
using Xunit;

namespace Ballast.Core.Tests;

public class SetupScriptsTests
{
    const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIBallastTestKeyBallastTestKeyBallastTestKey0 ballast";
    const string Dir = "/tmp/ballast-setup.abcd1234";
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    static int Count(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void AddKeySimple_AddsTheKeyOnlyWhereItIsMissing()
    {
        var script = SetupScripts.AddKeySimple(Key + "\n");

        Assert.StartsWith($"k='{Key}'\numask 077\n", script);
        Assert.Equal(1, Count(script, Key));
        Assert.Contains("grep -qxF \"$k\" \"$HOME/.ssh/authorized_keys\" || printf '%s\\n' \"$k\" >> \"$HOME/.ssh/authorized_keys\"\n", script);
        Assert.Contains("grep -qxF \"$k\" /etc/config/ssh/authorized_keys || printf '%s\\n' \"$k\" >> /etc/config/ssh/authorized_keys\n", script);
        Assert.EndsWith("echo \"  key added for $(id -un)\"\n", script);
        Assert.DoesNotContain('\r', script);
    }

    [Theory]
    [InlineData("ssh-ed25519 AAAA x'; touch /tmp/ballast-pwned; '")]
    [InlineData("ssh-ed25519 AAAA one\nssh-ed25519 BBBB two")]
    [InlineData("not a key")]
    public void AddKeySimple_RejectsWhatIsNotOnePublicKey(string key) =>
        Assert.Throws<ArgumentException>(() => SetupScripts.AddKeySimple(key));

    [Fact]
    public async Task AddKeySimple_RunTwice_LeavesOneLine()
    {
        if (OperatingSystem.IsWindows()) return; // needs /bin/sh; CI runs it on Linux

        var home = Directory.CreateTempSubdirectory("ballast-home").FullName;
        try
        {
            for (var run = 0; run < 2; run++)
            {
                var result = await ProcessRunner.RunAsync("/bin/sh", ["-c", $"HOME='{home}'\n" + SetupScripts.AddKeySimple(Key)], Timeout);
                Assert.Equal((0, ""), (result.ExitCode, result.Stderr));
            }
            Assert.Equal(Key + "\n", File.ReadAllText(Path.Combine(home, ".ssh", "authorized_keys")));
        }
        finally { Directory.Delete(home, recursive: true); }
    }

    [Theory]
    [InlineData(Key, true)]
    [InlineData("ssh-rsa AAAAB3NzaC1yc2E=", true)] // the comment is optional
    [InlineData("ecdsa-sha2-nistp256 AAAAE2VjZHNh+/== me@my pc", true)]
    [InlineData("sk-ssh-ed25519@openssh.com AAAAGnNr key", true)]
    [InlineData("", false)]
    [InlineData("ssh-ed25519", false)]
    [InlineData("ssh-ed25519 not*base64", false)]
    [InlineData("ssh-ed25519 AAAA it's mine", false)] // a quote would end the script's own quotes
    [InlineData("ssh-ed25519 AAAA a\nssh-ed25519 BBBB b", false)]
    [InlineData(Key + "\n", false)]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----", false)]
    public void IsValidPublicKey_IsTheRuleFromDeployKey(string key, bool valid) =>
        Assert.Equal(valid, SetupScripts.IsValidPublicKey(key));

    [Fact]
    public void StageAndRunWithSudo_StagesEachFileRunsTheCommandAndCleansUp()
    {
        var files = new Dictionary<string, string>
        {
            ["install-key.sh"] = BundledAgent.KeyInstaller(),
            ["install.sh"] = BundledAgent.Installer(),
            ["ballast-agent"] = BundledAgent.Script(),
            ["key.pub"] = Key + "\r\n",
            ["note"] = "BALLAST_EOF inside a line is fine",
        };

        var script = SetupScripts.StageAndRunWithSudo(Dir, files, "sh install.sh");

        // No -p: a folder that is already there is somebody else's, and the script must not use it.
        Assert.StartsWith($"mkdir -m 700 {Dir} || exit 1\n", script);
        // A file that can't be written stops the script, and removes the folder, before sudo runs anything.
        var start = $"<<'BALLAST_EOF' || {{ rm -rf {Dir}; exit 1; }}\n";
        Assert.Equal(files.Count, Count(script, start));
        Assert.Equal(files.Count, Count(script, "\nBALLAST_EOF\n"));
        Assert.All(files.Keys, name => Assert.Contains($"cat > '{Dir}/{name}' {start}", script));
        Assert.Contains($"'{Dir}/install.sh' {start}{BundledAgent.Installer().TrimEnd('\n')}\nBALLAST_EOF\n", script);
        Assert.Contains($"'{Dir}/key.pub' {start}{Key}\nBALLAST_EOF\n", script);
        Assert.EndsWith($"cd {Dir} && sudo -S -p '' sh install.sh; rc=$?; rm -rf {Dir}; exit $rc\n", script);
        Assert.DoesNotContain('\r', script);
        // The script travels as one SSH exec request, and 32 KB is all a server has to accept (RFC 4253, 6.1).
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(script), 1, 32_000);
    }

    [Theory]
    [InlineData("BALLAST_EOF")]
    [InlineData("echo a\nBALLAST_EOF\ntouch /tmp/ballast-pwned\n")]
    [InlineData("echo a\r\nBALLAST_EOF\r\necho b\r\n")]
    public void StageAndRunWithSudo_RejectsABodyThatEndsItsHereDoc(string body) =>
        Assert.Throws<ArgumentException>(() =>
            SetupScripts.StageAndRunWithSudo(Dir, new Dictionary<string, string> { ["t.sh"] = body }, "sh t.sh"));

    [Theory]
    [InlineData("", "t.sh")]
    [InlineData("/", "t.sh")]
    [InlineData("/tmp", "t.sh")]
    [InlineData("/tmp/ballast-setup.abcd1234 /", "t.sh")]
    [InlineData("/tmp/ballast-setup.abcd1234/..", "t.sh")]
    [InlineData(Dir, "")]
    [InlineData(Dir, "../t.sh")]
    [InlineData(Dir, "a/t.sh")]
    [InlineData(Dir, "t's.sh")]
    [InlineData(Dir, "t .sh")]
    public void StageAndRunWithSudo_RejectsAnUnsafeFolderOrFileName(string dir, string name) =>
        Assert.Throws<ArgumentException>(() =>
            SetupScripts.StageAndRunWithSudo(dir, new Dictionary<string, string> { [name] = "echo ok" }, "sh t.sh"));

    [Theory]
    [InlineData("sh t.sh\ntouch /tmp/ballast-pwned")]
    [InlineData("sh t.sh\r")]
    public void StageAndRunWithSudo_RejectsACommandOfMoreThanOneLine(string command) =>
        Assert.Throws<ArgumentException>(() =>
            SetupScripts.StageAndRunWithSudo(Dir, new Dictionary<string, string> { ["t.sh"] = "echo ok" }, command));

    [Fact]
    public void NewStagingDir_IsRandomAndAccepted()
    {
        var dir = SetupScripts.NewStagingDir();

        Assert.Matches(@"^/tmp/ballast-setup\.[a-z0-9]{8}$", dir);
        Assert.NotEqual(dir, SetupScripts.NewStagingDir());
        Assert.Contains($"rm -rf {dir};", SetupScripts.StageAndRunWithSudo(dir, new Dictionary<string, string>(), "true"));
    }

    [Fact]
    public void Redact_ReplacesEveryOccurrence()
    {
        // Four U+2022 bullets, spelled by code point once so a wrongly decoded source file can't hide.
        Assert.Equal("x " + new string((char)0x2022, 4) + " y", SetupScripts.Redact("x p@$s'w0rd y", "p@$s'w0rd"));
        Assert.Equal("•••• and ••••", SetupScripts.Redact("pw and pw", "pw"));
        Assert.Equal("nothing to hide", SetupScripts.Redact("nothing to hide", ""));
    }

    // Review Focus 1: the password reaches sudo only on stdin, byte for byte, whatever characters it has.
    [Fact]
    public async Task StageAndRunWithSudo_GivesSudoThePasswordOnStdin()
    {
        if (OperatingSystem.IsWindows()) return; // needs /bin/sh; CI runs it on Linux

        const string password = "a'b$c \"d\\e";
        var bin = Directory.CreateTempSubdirectory("ballast-fake-sudo").FullName;
        try
        {
            // Stands in for sudo: leaves a mark that it ran, takes one line from stdin as the password,
            // then runs the command.
            var sudo = Path.Combine(bin, "sudo");
            var ran = Path.Combine(bin, "ran");
            File.WriteAllText(sudo, string.Join('\n',
                "#!/bin/sh",
                ": > \"${0%/*}/ran\"",
                "IFS= read -r pw",
                "[ \"$pw\" = \"$(cat \"${0%/*}/expected\")\" ] || { echo \"fake sudo: wrong password: $pw\" >&2; exit 97; }",
                "[ \"$1\" = -S ] && [ \"$2\" = -p ] && [ -z \"$3\" ] || { echo \"fake sudo: wrong options: $*\" >&2; exit 98; }",
                "shift 3",
                "exec \"$@\"",
                ""));
            File.SetUnixFileMode(sudo, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.WriteAllText(Path.Combine(bin, "expected"), password);

            async Task<(ProcessResult Result, string Dir)> Run(string body, string stdin, bool premade = false)
            {
                var dir = SetupScripts.NewStagingDir();
                if (premade) Directory.CreateDirectory(dir);
                var script = SetupScripts.StageAndRunWithSudo(dir, new Dictionary<string, string> { ["t.sh"] = body }, "sh t.sh");
                return (await ProcessRunner.RunAsync("/bin/sh", ["-c", $"PATH='{bin}':\"$PATH\"\n" + script], Timeout, stdin), dir);
            }

            // A folder that is already there is not ours: it is left alone, nothing is staged, sudo never starts.
            var (taken, takenDir) = await Run("echo ok", password + "\n", premade: true);
            Assert.True(Directory.Exists(takenDir));
            Assert.Empty(Directory.GetFileSystemEntries(takenDir));
            Directory.Delete(takenDir);
            Assert.NotEqual(0, taken.ExitCode);
            Assert.False(File.Exists(ran));

            var (ok, okDir) = await Run("echo ok", password + "\n");
            Assert.Equal((0, "ok\n", ""), (ok.ExitCode, ok.Stdout, ok.Stderr));
            Assert.False(Directory.Exists(okDir));
            Assert.True(File.Exists(ran));

            // The command's own exit code comes back, and the folder is removed all the same.
            var (failed, failedDir) = await Run("exit 7", password + "\n");
            Assert.Equal(7, failed.ExitCode);
            Assert.False(Directory.Exists(failedDir));

            var (refused, _) = await Run("echo ok", "not the password\n");
            Assert.Equal((97, ""), (refused.ExitCode, refused.Stdout));
        }
        finally { Directory.Delete(bin, recursive: true); }
    }
}
