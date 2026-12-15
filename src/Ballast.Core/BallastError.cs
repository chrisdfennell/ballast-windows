// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/BallastError.swift.

namespace Ballast.Core;

public enum BallastErrorKind
{
    NotConfigured, HostUnreachable, HostKeyUnverified, SshAuthFailed, SshFailed, SshNotFound, TimedOut,
    AgentMissing, AgentOutdated, SudoDenied, DockerNotFound, DockerUnavailable, AgentFailed, Parse,
}

/// <summary>
/// Everything that can go wrong between the tray and the NAS, kept as distinct
/// cases because the common failures have completely different fixes.
/// </summary>
public sealed class BallastException : Exception
{
    public BallastErrorKind Kind { get; }
    public string Detail { get; }
    public int ExitCode { get; }

    public BallastException(BallastErrorKind kind, string detail = "", int exitCode = 0, Exception? inner = null)
        : base($"{TitleFor(kind)}: {detail}", inner)
    {
        Kind = kind;
        Detail = detail;
        ExitCode = exitCode;
    }

    public static BallastException FromParse(AgentParseException e) => new(BallastErrorKind.Parse, e.Message, inner: e);

    /// <summary>
    /// Classifies a finished SSH invocation: the agent's own sentinels first,
    /// then sudo, then SSH's own diagnostics.
    /// </summary>
    public static BallastException Classify(int exitCode, string stderr, bool timedOut)
    {
        if (timedOut) return new(BallastErrorKind.TimedOut);

        stderr = WithoutLoginNoise(stderr);
        var lower = stderr.ToLowerInvariant();

        if (lower.Contains("ballast: docker-not-found")) return new(BallastErrorKind.DockerNotFound);
        if (lower.Contains("ballast: usage:")) return new(BallastErrorKind.AgentOutdated);
        if (lower.Contains("ballast: docker-unavailable") || lower.Contains("ballast: inspect-failed"))
            return new(BallastErrorKind.DockerUnavailable);
        if (AgentReason(stderr) is { } reason) return new(BallastErrorKind.AgentFailed, reason, exitCode);

        if (lower.Contains("password is required") || lower.Contains("no tty present")
            || lower.Contains("terminal is required") || lower.Contains("sudo: a password"))
            return new(BallastErrorKind.SudoDenied);

        if (exitCode == 127 || (lower.Contains("ballast-agent")
            && (lower.Contains("command not found") || lower.Contains("no such file or directory") || lower.Contains("not found"))))
            return new(BallastErrorKind.AgentMissing);

        if (lower.Contains("host key verification failed")) return new(BallastErrorKind.HostKeyUnverified);
        if (lower.Contains("permission denied") || lower.Contains("too many authentication failures"))
            return new(BallastErrorKind.SshAuthFailed, FirstLine(stderr));
        if (lower.Contains("could not resolve hostname") || lower.Contains("name or service not known")
            || lower.Contains("no such host is known") || lower.Contains("no route to host")
            || lower.Contains("connection refused") || lower.Contains("connection timed out")
            || lower.Contains("operation timed out") || lower.Contains("network is unreachable")
            || lower.Contains("connection closed") || lower.Contains("connection reset"))
            return new(BallastErrorKind.HostUnreachable, FirstLine(stderr));

        if (exitCode == 255) return new(BallastErrorKind.SshFailed, FirstLine(stderr), exitCode);
        return new(BallastErrorKind.AgentFailed, FirstLine(stderr), exitCode);
    }

    /// <summary>Drops lines sshd prints on every login, whatever the command did.</summary>
    private static string WithoutLoginNoise(string text) =>
        string.Join("\n", text.Replace("\r\n", "\n").Split('\n')
            .Where(l => !l.TrimStart().StartsWith("could not chdir to home directory", StringComparison.OrdinalIgnoreCase)));

    private static string? AgentReason(string text)
    {
        const string prefix = "ballast: ";
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
        return line?[prefix.Length..];
    }

    private static string FirstLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";

    public string Title => TitleFor(Kind);

    private static string TitleFor(BallastErrorKind kind) => kind switch
    {
        BallastErrorKind.NotConfigured => "Not set up yet",
        BallastErrorKind.HostUnreachable => "Can't reach the NAS",
        BallastErrorKind.HostKeyUnverified => "Unrecognised SSH host key",
        BallastErrorKind.SshAuthFailed => "SSH login refused",
        BallastErrorKind.SshFailed => "SSH failed",
        BallastErrorKind.SshNotFound => "ssh.exe not found",
        BallastErrorKind.TimedOut => "The NAS didn't respond in time",
        BallastErrorKind.AgentMissing => "Agent not installed",
        BallastErrorKind.AgentOutdated => "Agent needs updating",
        BallastErrorKind.SudoDenied => "Agent can't run without a password",
        BallastErrorKind.DockerNotFound => "No Docker on the NAS",
        BallastErrorKind.DockerUnavailable => "Docker isn't responding",
        BallastErrorKind.AgentFailed => "The agent returned an error",
        BallastErrorKind.Parse => "Couldn't read the agent's output",
        _ => "Error",
    };

    /// <summary>The actionable half of the message.</summary>
    public string Hint => Kind switch
    {
        BallastErrorKind.NotConfigured => "Add your NAS's SSH destination in Settings.",
        BallastErrorKind.HostUnreachable => Detail.Length == 0 ? "Check that the NAS is powered on and reachable." : Detail,
        BallastErrorKind.HostKeyUnverified => "Connect once with ssh in a terminal to accept the host key.",
        BallastErrorKind.SshAuthFailed => "Check that your SSH key is authorized for this user on the NAS.",
        BallastErrorKind.SshFailed => Detail.Length == 0 ? "Try the same ssh command in a terminal to see the error." : Detail,
        BallastErrorKind.SshNotFound => "Install the OpenSSH Client (Settings → System → Optional features), or set its path in Settings.",
        BallastErrorKind.TimedOut => "The NAS may be asleep or under heavy load.",
        BallastErrorKind.AgentMissing => "Run Set up again from the tray menu to reinstall the agent (an OS update can clear /usr/local/bin), or switch the agent in Settings to \"Send the script with each call\".",
        BallastErrorKind.AgentOutdated => "Run Set up again from the tray menu to update the agent on the NAS.",
        BallastErrorKind.SudoDenied => "Run Set up again from the tray menu to reinstall the sudo rule, or turn off \"Use sudo\" in Settings if this user can run docker directly.",
        BallastErrorKind.DockerNotFound => "Install Container Manager (Synology) or Container Station (QNAP) on the NAS.",
        BallastErrorKind.DockerUnavailable => "Start Container Manager or Container Station on the NAS.",
        BallastErrorKind.AgentFailed => Detail.Length == 0 ? $"The agent exited with code {ExitCode}." : Detail,
        BallastErrorKind.Parse => Detail,
        _ => Detail,
    };
}
