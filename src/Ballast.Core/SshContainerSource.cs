// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/SSHContainerSource.swift.

using System.Text.RegularExpressions;

namespace Ballast.Core;

/// <summary>How the agent script reaches the NAS.</summary>
public enum AgentMode
{
    /// <summary>
    /// The original Ballast setup: the agent is installed on the NAS (by
    /// nas/deploy.ps1) and run by path, usually through a scoped sudo grant.
    /// </summary>
    Installed,

    /// <summary>
    /// Nothing installed: the bundled agent script is piped over SSH on every
    /// call and run with <c>sh -s</c>. Suits a NAS whose root file system is
    /// reset on reboot (QNAP), when the SSH user can already run docker.
    /// </summary>
    Inline,
}

/// <summary>
/// Talks to <c>ballast-agent</c> on the NAS over SSH, by running Windows' own
/// OpenSSH client (ssh.exe). That reuses the user's existing keys, agent and
/// %USERPROFILE%\.ssh\config aliases, so the app stores no credentials.
/// </summary>
public sealed class SshContainerSource : IContainerSource
{
    public const string DefaultAgentPath = "/usr/local/bin/ballast-agent";

    public required string Destination { get; init; }
    public string AgentPath { get; init; } = DefaultAgentPath;
    public AgentMode Mode { get; init; } = AgentMode.Installed;
    public bool UseSudo { get; init; } = true;
    public string SshExecutable { get; init; } = DefaultSshExecutable();
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>The agent script sent in Inline mode.</summary>
    public Func<string> InlineScript { get; init; } = BundledAgent.Script;

    /// <summary>Windows 10/11 ship OpenSSH here; otherwise rely on PATH.</summary>
    public static string DefaultSshExecutable()
    {
        if (OperatingSystem.IsWindows())
        {
            var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh.exe");
            if (File.Exists(system)) return system;
            return "ssh.exe";
        }
        return "ssh";
    }

    /// <summary>
    /// The key setup makes (id_ballast) is offered first when it exists, then
    /// ssh's usual default names, because naming any key stops ssh trying its defaults.
    /// </summary>
    public static IReadOnlyList<string> IdentityFiles(string? home = null)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sshDir = Path.Combine(home, ".ssh");
        var setupKey = Path.Combine(sshDir, "id_ballast");
        if (!File.Exists(setupKey)) return [];
        string[] names = ["id_ballast", "id_rsa", "id_ecdsa", "id_ecdsa_sk", "id_ed25519", "id_ed25519_sk"];
        return names.Select(n => Path.Combine(sshDir, n)).Where(File.Exists).ToList();
    }

    public async Task<AgentListOutput> FetchAsync()
    {
        var output = await RunAgentAsync("list").ConfigureAwait(false);
        try { return AgentOutputParser.ParseList(output); }
        catch (AgentParseException e) { throw BallastException.FromParse(e); }
    }

    public async Task<AgentCheck> CheckAsync() => ParseCheck(await RunAgentAsync("check").ConfigureAwait(false));

    public async Task<IReadOnlyList<LogLine>> LogsAsync(string container)
    {
        var output = await RunAgentAsync("logs", container, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        try { return AgentOutputParser.ParseLogs(output); }
        catch (AgentParseException e) { throw BallastException.FromParse(e); }
    }

    public async Task<Dictionary<string, ContainerStats>> StatsAsync()
    {
        // docker stats samples for a second or two before it answers.
        var output = await RunAgentAsync("stats", timeout: TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        try { return AgentOutputParser.ParseStats(output); }
        catch (AgentParseException e) { throw BallastException.FromParse(e); }
    }

    public async Task<IReadOnlyList<DiskUsage>> DiskAsync()
    {
        var output = await RunAgentAsync("disk").ConfigureAwait(false);
        try { return AgentOutputParser.ParseDisk(output); }
        catch (AgentParseException e) { throw BallastException.FromParse(e); }
    }

    public async Task<Dictionary<string, ContainerImage>> ImagesAsync()
    {
        var output = await RunAgentAsync("images").ConfigureAwait(false);
        try { return AgentOutputParser.ParseImages(output); }
        catch (AgentParseException e) { throw BallastException.FromParse(e); }
    }

    public Task PerformAsync(ContainerAction action, string container) =>
        // Stopping can take Docker's whole grace period, so this waits longer than a listing.
        RunAgentAsync(action.Subcommand(), container, TimeSpan.FromSeconds(45));

    private async Task<string> RunAgentAsync(string subcommand, string? argument = null, TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(Destination)) throw new BallastException(BallastErrorKind.NotConfigured);

        var result = await ProcessRunner.RunAsync(
            SshExecutable,
            SshArguments(Destination, AgentPath, subcommand, argument, IdentityFiles(), Mode, UseSudo),
            timeout ?? Timeout,
            Mode == AgentMode.Inline ? InlineScript() : null).ConfigureAwait(false);

        if (result.LaunchFailed) throw new BallastException(BallastErrorKind.SshNotFound, result.Stderr);
        if (result.ExitCode != 0 || result.TimedOut)
            throw BallastException.Classify(result.ExitCode, result.Stderr, result.TimedOut);
        return result.Stdout;
    }

    internal static readonly Regex SafeArgument = new(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.Compiled);
    internal static readonly Regex SafePath = new(@"^/[A-Za-z0-9_./-]+$", RegexOptions.Compiled);

    /// <summary>Built as a static function so the exact flags are easy to assert on.</summary>
    public static List<string> SshArguments(
        string destination,
        string agentPath,
        string subcommand,
        string? argument = null,
        IReadOnlyList<string>? identityFiles = null,
        AgentMode mode = AgentMode.Installed,
        bool useSudo = true)
    {
        var args = new List<string>
        {
            // Never prompt: a password or host-key prompt from a background refresh
            // would hang invisibly, so fail fast and report instead.
            "-o", "BatchMode=yes",
            "-o", "ConnectTimeout=5",
            "-o", "ServerAliveInterval=5",
            "-o", "ServerAliveCountMax=2",
            "-o", "LogLevel=ERROR",
            // Windows' OpenSSH has no connection multiplexing (ControlMaster), so
            // unlike the Mac version each refresh makes a fresh connection.
            "-T",
        };
        AddKeysAndDestination(args, destination, identityFiles);

        // ssh joins everything after the destination into one remote shell command,
        // so every word is checked to be shell-inert rather than quoted.
        if (useSudo) args.AddRange(["sudo", "-n"]);
        if (mode == AgentMode.Inline)
        {
            args.AddRange(["sh", "-s", "--"]);
        }
        else
        {
            if (!SafePath.IsMatch(agentPath))
                throw new BallastException(BallastErrorKind.NotConfigured, "The agent path must be an absolute path with no spaces.");
            args.Add(agentPath);
        }
        args.Add(subcommand);
        if (argument is not null)
        {
            if (!SafeArgument.IsMatch(argument))
                throw new BallastException(BallastErrorKind.AgentFailed, $"Refusing an unusual container reference: {argument}");
            args.Add(argument);
        }
        return args;
    }

    /// <summary>
    /// The identity files, then the destination (an ssh:// URI becomes -p and user@host).
    /// Shared with <see cref="ShellCommand"/> so both reach the NAS the same way.
    /// </summary>
    internal static void AddKeysAndDestination(List<string> args, string destination, IReadOnlyList<string>? identityFiles)
    {
        foreach (var path in identityFiles ?? [])
            args.AddRange(["-o", $"IdentityFile={path}"]);
        // Setup saves ssh://user@host:port off port 22. Hand ssh.exe -p and user@host instead:
        // OpenSSH 9.x rejects the URI form when the host is a bracketed IPv6 address.
        if (destination.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(destination, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
                throw new BallastException(BallastErrorKind.NotConfigured, "Couldn't read the SSH destination.");
            var host = uri.Host.Trim('[', ']');
            if (host.StartsWith('-')) throw new BallastException(BallastErrorKind.NotConfigured, "Host can't start with '-'.");
            if (uri.Port > 0) args.AddRange(["-p", uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            destination = uri.UserInfo.Length > 0 ? $"{Uri.UnescapeDataString(uri.UserInfo)}@{host}" : host;
        }
        // A destination can't be allowed to look like an option.
        if (destination.StartsWith('-')) throw new BallastException(BallastErrorKind.NotConfigured, "Destination can't start with '-'.");
        args.Add(destination);
    }

    private AgentCheck ParseCheck(string output)
    {
        var fields = new Dictionary<string, string>();
        int? version = null;
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.StartsWith("#ballast ", StringComparison.Ordinal))
            {
                if (int.TryParse(raw["#ballast ".Length..].Trim(), out var v)) version = v;
                continue;
            }
            var space = raw.IndexOf(' ');
            if (space <= 0) continue;
            fields[raw[..space]] = raw[(space + 1)..].Trim();
        }

        if (version is null)
            throw BallastException.FromParse(new AgentParseException(AgentParseErrorKind.MissingHeader, "missing #ballast header"));
        if (version != AgentOutputParser.SupportedProtocolVersion)
            throw BallastException.FromParse(new AgentParseException(AgentParseErrorKind.UnsupportedProtocol,
                $"agent speaks protocol {version}; this app supports {AgentOutputParser.SupportedProtocolVersion}"));

        return new AgentCheck(
            version.Value,
            fields.GetValueOrDefault("docker-path", ""),
            fields.GetValueOrDefault("docker-server", ""),
            fields.GetValueOrDefault("agent-path", Mode == AgentMode.Inline ? "(sent with each call)" : AgentPath),
            int.TryParse(fields.GetValueOrDefault("euid", ""), out var uid) ? uid : -1);
    }
}

/// <summary>The agent script, embedded in the app for Inline mode and for setup.</summary>
public static class BundledAgent
{
    public static string Script() => Resource("ballast-agent");
    public static string Installer() => Resource("install.sh");
    public static string KeyInstaller() => Resource("install-key.sh");

    private static string Resource(string name)
    {
        var asm = typeof(BundledAgent).Assembly;
        using var stream = asm.GetManifestResourceStream($"Ballast.Core.nas.{name}")
            ?? throw new InvalidOperationException($"missing embedded resource {name}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }
}
