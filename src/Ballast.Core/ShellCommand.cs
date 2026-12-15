using System.Text.RegularExpressions;

namespace Ballast.Core;

/// <summary>
/// The user's own interactive ssh session into a container. Deliberately not an agent
/// subcommand: the agent never runs exec, so this is the user's terminal, keys and sudo.
/// </summary>
public static class ShellCommand
{
    private static readonly Regex ContainerId = new("^[0-9a-f]{64}$", RegexOptions.Compiled);

    /// <summary>bash when the image has it, otherwise sh.</summary>
    private const string PickShell = "'command -v bash >/dev/null 2>&1 && exec bash || exec sh'";

    public static (string FileName, List<string> Arguments) Build(string sshExecutable, string destination,
        IReadOnlyList<string> identityFiles, bool useSudo, string dockerPath, string container, string? windowsTerminal)
    {
        if (!SshContainerSource.SafePath.IsMatch(dockerPath))
            throw new BallastException(BallastErrorKind.NotConfigured, "The docker path must be an absolute path with no spaces.");
        if (!ContainerId.IsMatch(container) && !SshContainerSource.SafeArgument.IsMatch(container))
            throw new BallastException(BallastErrorKind.NotConfigured, $"Refusing an unusual container reference: {container}");

        // -t for a real terminal; no BatchMode, because the user may have to answer sudo or a host key.
        var ssh = new List<string> { "-t" };
        SshContainerSource.AddKeysAndDestination(ssh, destination, identityFiles);
        // ssh joins these into one remote command line; every word above is shell-inert.
        if (useSudo) ssh.Add("sudo");
        ssh.AddRange([dockerPath, "exec", "-it", container, "sh", "-c", PickShell]);

        if (windowsTerminal is null) return (sshExecutable, ssh);
        return (windowsTerminal, ["new-tab", "--title", container, "--", sshExecutable, .. ssh]);
    }
}
