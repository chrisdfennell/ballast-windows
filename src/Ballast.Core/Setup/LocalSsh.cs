// Ballast for Windows — GPL-3.0.
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Ballast.Core.Setup;

/// <summary>What this PC's known_hosts says about the host key a NAS just showed.</summary>
public enum HostKeyStatus { Unknown, Matches, Changed }

/// <summary>One SSH host key: type and base64 as known_hosts writes them, and the fingerprint people compare.</summary>
public sealed record HostKeyInfo(string Type, string Base64, string Sha256Fingerprint)
{
    /// <summary>From the key blob as the server sent it. The fingerprint is the one ssh and <c>ssh-keygen -l</c> print.</summary>
    public static HostKeyInfo From(string type, byte[] blob) =>
        new(type, Convert.ToBase64String(blob), "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('='));
}

/// <summary>This PC's side of setup: the key, and which hosts ssh.exe will accept unattended.</summary>
public interface ILocalSsh
{
    /// <summary>Makes the id_ballast key, or reuses it, and returns the public key text.</summary>
    Task<string> EnsureKeyAsync(CancellationToken ct);

    Task<HostKeyStatus> CheckHostAsync(string host, int port, HostKeyInfo key, CancellationToken ct);

    /// <summary>
    /// The key types known_hosts lists for the host (such as <c>ssh-ed25519</c>), in file order, each once;
    /// empty when it lists none. Asking the NAS for one of these first is what keeps a known NAS from looking changed.
    /// </summary>
    Task<IReadOnlyList<string>> KnownKeyTypesAsync(string host, int port, CancellationToken ct);

    /// <summary>Scans the host's keys, checks <paramref name="seen"/> is one of them, and adds that one key to known_hosts.</summary>
    Task TrustHostAsync(string host, int port, HostKeyInfo seen, CancellationToken ct);
}

/// <summary>
/// Does it with Windows' own ssh-keygen and ssh-keyscan, in the files ssh.exe reads
/// (<c>&lt;home&gt;/.ssh</c>), so what setup leaves behind is exactly what a refresh uses.
/// </summary>
public sealed class LocalSsh(string home) : ILocalSsh
{
    private readonly string _sshDir = Path.Combine(home, ".ssh");
    private string KeyPath => Path.Combine(_sshDir, "id_ballast");
    private string KnownHostsPath => Path.Combine(_sshDir, "known_hosts");

    /// <summary>Runs one OpenSSH tool, given by its bare name. Tests replace it to stand in for a NAS.</summary>
    public Func<string, IReadOnlyList<string>, Task<ProcessResult>> RunTool { get; init; } =
        (tool, arguments) => ProcessRunner.RunAsync(Tool(tool), arguments, TimeSpan.FromSeconds(30));

    /// <summary>Windows 10/11 ship OpenSSH in System32; otherwise rely on PATH, as SshContainerSource does for ssh.</summary>
    public static string Tool(string name)
    {
        if (!OperatingSystem.IsWindows()) return name;
        var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", name + ".exe");
        return File.Exists(system) ? system : name + ".exe";
    }

    private static readonly Regex HostName = new(@"^[A-Za-z0-9_.:%-]+\z", RegexOptions.Compiled);

    /// <summary>How known_hosts names a host: lowercase as ssh looks it up, and <c>[host]:port</c> for any port but 22.</summary>
    public static string KnownHostsName(string host, int port)
    {
        // The name is written into known_hosts and handed to ssh-keyscan, so it can't be
        // a pattern (* ? ! ,), hold a space or a line break, or look like an option.
        if (!HostName.IsMatch(host) || host.StartsWith('-'))
            throw new SetupException(SetupErrorKind.BadInput, "That NAS address has characters an address can't have.", host);
        if (port is < 1 or > 65535)
            throw new SetupException(SetupErrorKind.BadInput, "The SSH port has to be a number from 1 to 65535.", port.ToString());
        host = host.ToLowerInvariant();
        return port == 22 ? host : $"[{host}]:{port}";
    }

    public async Task<string> EnsureKeyAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_sshDir);
        if (!File.Exists(KeyPath))
        {
            var made = await RunAsync("ssh-keygen", ["-q", "-t", "ed25519", "-f", KeyPath, "-N", "", "-C", "ballast"], ct).ConfigureAwait(false);
            if (made.ExitCode != 0)
                throw new SetupException(SetupErrorKind.Other, "Couldn't make a key for Ballast on this PC.", made.Stderr.Trim());
        }

        // Reading the key with an empty passphrase proves ssh.exe can use it unattended.
        // -P "" also keeps ssh-keygen from waiting on a passphrase prompt nobody sees.
        var read = await RunAsync("ssh-keygen", ["-y", "-P", "", "-f", KeyPath], ct).ConfigureAwait(false);
        var derived = Fields(read.Stdout); // type, key data, and a comment if this ssh-keygen prints one
        if (read.ExitCode != 0 || derived.Length < 2)
            throw read.Stderr.Contains("passphrase", StringComparison.OrdinalIgnoreCase)
                ? new SetupException(SetupErrorKind.KeyHasPassphrase,
                    "The id_ballast key on this PC has a passphrase, so it wasn't made by Ballast and can't be used unattended. Move or rename it, then try again.",
                    read.Stderr.Trim())
                : new SetupException(SetupErrorKind.Other, "Couldn't read the id_ballast key on this PC.", read.Stderr.Trim());

        // ssh.exe signs in with the private key, so a .pub that is missing, empty or from another key
        // would put the wrong key on the NAS. One that matches is kept as it is, comment and all.
        var publicKeyPath = KeyPath + ".pub";
        if (!File.Exists(publicKeyPath) || Fields(File.ReadAllText(publicKeyPath)).ElementAtOrDefault(1) != derived[1])
            File.WriteAllText(publicKeyPath, $"{derived[0]} {derived[1]} ballast\n");
        // The file's text, not ssh-keygen's: the NAS skips a key only when that exact line is already there.
        return File.ReadAllText(publicKeyPath).Trim();
    }

    public async Task<HostKeyStatus> CheckHostAsync(string host, int port, HostKeyInfo key, CancellationToken ct) =>
        Status(await KnownKeysAsync(KnownHostsName(host, port), ct).ConfigureAwait(false), key);

    public async Task<IReadOnlyList<string>> KnownKeyTypesAsync(string host, int port, CancellationToken ct) =>
        (await KnownKeysAsync(KnownHostsName(host, port), ct).ConfigureAwait(false)).Select(k => k.Type).Distinct().ToList();

    public async Task TrustHostAsync(string host, int port, HostKeyInfo seen, CancellationToken ct)
    {
        var name = KnownHostsName(host, port);
        var status = Status(await KnownKeysAsync(name, ct).ConfigureAwait(false), seen);
        if (status == HostKeyStatus.Matches) return; // already trusted: nothing to add
        // A new line next to the old key would make ssh.exe accept both, which is overwriting it in all but name.
        if (status == HostKeyStatus.Changed)
            throw new SetupException(SetupErrorKind.HostKeyChanged,
                $"This isn't the NAS this PC knew as {host}: it has a different fingerprint now. Nothing on this PC was changed.",
                $"known_hosts lists another key for {name} ({KnownHostsPath}).");

        var scan = await RunAsync("ssh-keyscan", ["-p", port.ToString(), "-T", "5", host], ct).ConfigureAwait(false);
        var scanned = Keys(scan.Stdout);
        var match = scanned.FirstOrDefault(k => k.Base64 == seen.Base64);
        if (match == default)
        {
            // A scan that was stopped, failed or came back empty says nothing about the key: only a full one can disagree.
            if (scan.ExitCode != 0 || scanned.Count == 0)
            {
                var details = scan.Stderr.Trim();
                if (details.Length == 0)
                    details = scan.TimedOut ? "ssh-keyscan didn't finish in time." : $"ssh-keyscan found no keys (exit code {scan.ExitCode}).";
                throw new SetupException(SetupErrorKind.Unreachable, $"Couldn't read {host}'s fingerprint (no answer on port {port}).", details);
            }
            throw new SetupException(SetupErrorKind.HostKeyMismatch,
                $"A second check of {host} showed a different fingerprint than at sign-in, so this PC doesn't trust it. If this happens again, something else on your network may be answering in your NAS's place.",
                scan.Stderr.Trim());
        }

        // Only the key that was seen at sign-in. The scan's other keys are unchecked, and ssh.exe
        // asks a host for the key types it already knows first, so this one line is enough.
        Directory.CreateDirectory(_sshDir);
        // Append only: nothing already in the file is rewritten or removed.
        var existing = File.Exists(KnownHostsPath) ? File.ReadAllText(KnownHostsPath) : "";
        File.AppendAllText(KnownHostsPath, (existing.Length > 0 && !existing.EndsWith('\n') ? "\n" : "") + $"{name} {match.Type} {match.Base64}\n");
    }

    /// <summary>Compared by key data only: SSH.NET may name an ssh-rsa key by its signature algorithm (rsa-sha2-512).</summary>
    private static HostKeyStatus Status(List<(string Type, string Base64)> known, HostKeyInfo seen) =>
        known.Count == 0 ? HostKeyStatus.Unknown
        : known.Any(k => k.Base64 == seen.Base64) ? HostKeyStatus.Matches
        : HostKeyStatus.Changed;

    /// <summary>The keys known_hosts lists for a name. ssh-keygen does the lookup, so hashed entries count too.</summary>
    private async Task<List<(string Type, string Base64)>> KnownKeysAsync(string name, CancellationToken ct)
    {
        if (!File.Exists(KnownHostsPath)) return [];
        var found = await RunAsync("ssh-keygen", ["-F", name, "-f", KnownHostsPath], ct).ConfigureAwait(false);
        // 0 is found and 1 is not found. Anything else means the file couldn't be read, and that must not pass for "unknown".
        if (found.ExitCode is not (0 or 1))
            throw new SetupException(SetupErrorKind.Other, "Couldn't read this PC's list of known SSH hosts (known_hosts).", found.Stderr.Trim());
        return Keys(found.Stdout);
    }

    /// <summary>
    /// The "name type base64" lines of ssh-keygen -F or ssh-keyscan output. Comment lines (#) are
    /// skipped, and so are @cert-authority and @revoked lines: those aren't a host's own key.
    /// </summary>
    private static List<(string Type, string Base64)> Keys(string output) =>
        output.Split('\n')
            .Select(Fields)
            .Where(fields => fields.Length >= 3 && fields[0][0] is not ('#' or '@'))
            .Select(fields => (fields[1], fields[2]))
            .ToList();

    /// <summary>The words of a line, split at any white space.</summary>
    private static string[] Fields(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private async Task<ProcessResult> RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // shortcut: a cancel stops the waiting, the tool itself runs on to its own end (30 s at most); pass the token into ProcessRunner if that ever matters.
        var result = await RunTool(tool, arguments).WaitAsync(ct).ConfigureAwait(false);
        if (result.LaunchFailed)
            throw new SetupException(SetupErrorKind.Other,
                $"Couldn't start {tool}. Install the OpenSSH Client (Windows Settings > System > Optional features), then try again.",
                result.Stderr.Trim());
        return result;
    }
}
