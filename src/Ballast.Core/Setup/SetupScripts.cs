// Ballast for Windows — GPL-3.0.
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Ballast.Core.Setup;

/// <summary>
/// The POSIX shell text the setup wizard sends to the NAS. Only text: nothing here runs
/// anything. No script takes the NAS password; it reaches sudo as standard input only.
/// </summary>
public static class SetupScripts
{
    const string EndOfFile = "BALLAST_EOF";

    /// <summary>
    /// The key check from <c>nas/deploy-key.ps1</c>: one line of type, base64 and an optional
    /// comment with no quote in it, because <see cref="AddKeySimple"/> puts the key in single quotes.
    /// </summary>
    public static bool IsValidPublicKey(string key) => Regex.IsMatch(key,
        @"^(ssh-(rsa|ed25519|dss)|ecdsa-sha2-[a-z0-9-]+|sk-[a-z0-9@.-]+) [A-Za-z0-9+/=]+( [^'\r\n]*)?\z");

    /// <summary>
    /// Adds the key to the account's own authorized_keys, and on QNAP also under /etc/config/ssh,
    /// which survives a reboot. The <c>-Simple</c> script of <c>nas/deploy-key.ps1</c>, unchanged.
    /// </summary>
    public static string AddKeySimple(string publicKey)
    {
        var key = publicKey.Trim();
        if (!IsValidPublicKey(key))
            throw new ArgumentException("That doesn't look like an SSH public key.", nameof(publicKey));

        // This file may be checked out with CRLF; the NAS's shell needs LF.
        return $"""
            k='{key}'
            umask 077
            mkdir -p "$HOME/.ssh" && touch "$HOME/.ssh/authorized_keys" || exit 1
            grep -qxF "$k" "$HOME/.ssh/authorized_keys" || printf '%s\n' "$k" >> "$HOME/.ssh/authorized_keys"
            chmod 700 "$HOME/.ssh"; chmod 600 "$HOME/.ssh/authorized_keys"
            if [ -d /etc/config/ssh ] && [ "$(id -u)" = 0 ]; then
                touch /etc/config/ssh/authorized_keys
                grep -qxF "$k" /etc/config/ssh/authorized_keys || printf '%s\n' "$k" >> /etc/config/ssh/authorized_keys
                chmod 600 /etc/config/ssh/authorized_keys
                echo "  also saved in /etc/config/ssh, which QNAP keeps across reboots"
            fi
            echo "  key added for $(id -un)"
            """.Replace("\r\n", "\n") + "\n";
    }

    /// <summary>
    /// One script that makes <paramref name="dir"/>, writes <paramref name="files"/> into it, runs
    /// <paramref name="command"/> there with sudo, removes the folder whatever happened, and
    /// exits with the command's exit code. Run it as the remote command itself, not piped into
    /// <c>sh -s</c>: its standard input is the password and a newline, which sudo reads (-S)
    /// without printing a prompt (-p ''). <paramref name="command"/> is one line of shell text,
    /// so the caller checks whatever it puts into it.
    /// </summary>
    public static string StageAndRunWithSudo(string dir, IReadOnlyDictionary<string, string> files, string command)
    {
        // The script ends by deleting this folder, so it takes only one NewStagingDir made.
        if (!Regex.IsMatch(dir, @"^/tmp/ballast-setup\.[a-z0-9]{8}\z"))
            throw new ArgumentException($"Not a setup staging folder: {dir}", nameof(dir));

        // A second line would run without sudo, and its exit code would replace the command's.
        if (command.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException("The command must be one line.", nameof(command));

        // No -p: the name shows in the NAS's process list before this runs, and a folder (or link)
        // that is already there is somebody else's. Root must not run files from it.
        var script = new StringBuilder($"mkdir -m 700 {dir} || exit 1\n");
        foreach (var (name, text) in files)
        {
            if (!Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9_.-]*\z"))
                throw new ArgumentException($"Not a plain file name: {name}", nameof(files));

            var body = text.Replace("\r\n", "\n").TrimEnd('\n');
            // Such a line would end the here-doc, and the shell would run the rest of the file.
            if (body.Split('\n').Contains(EndOfFile))
                throw new ArgumentException($"{name} has a line that is only {EndOfFile}.", nameof(files));

            // A file that didn't arrive whole must never be run as root: stop before sudo.
            script.Append($"cat > '{dir}/{name}' <<'{EndOfFile}' || {{ rm -rf {dir}; exit 1; }}\n{body}\n{EndOfFile}\n");
        }
        return script.Append($"cd {dir} && sudo -S -p '' {command}; rc=$?; rm -rf {dir}; exit $rc\n").ToString();
    }

    /// <summary>A new folder name under /tmp for one <see cref="StageAndRunWithSudo"/> run.</summary>
    public static string NewStagingDir() =>
        // Unguessable, so nobody else on the NAS can have put their own files there first.
        "/tmp/ballast-setup." + RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789", 8);

    /// <summary>Takes the password out of text that is about to be shown or logged.</summary>
    public static string Redact(string text, string password) =>
        password.Length == 0 ? text : text.Replace(password, "••••");
}
