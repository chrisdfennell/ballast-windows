// Ballast for Windows — GPL-3.0.
namespace Ballast.Core.Setup;

/// <summary>Why setup stopped. Each kind has its own plain sentence and its own fix.</summary>
public enum SetupErrorKind
{
    Unreachable, SshOff, WrongPassword, SshNotAllowed, SudoRefused, SudoNeedsTty, DockerNotFound, KeyNotAccepted,
    HostKeyChanged, HostKeyMismatch, HostKeyRejected, KeyHasPassphrase, BadInput, Canceled, Other,
}

/// <summary>
/// A setup step failed. <c>Message</c> is the plain sentence the wizard shows;
/// <see cref="Details"/> is the tool output behind "Show details", with the password already removed.
/// </summary>
public sealed class SetupException(SetupErrorKind kind, string message, string details = "") : Exception(message)
{
    public SetupErrorKind Kind { get; } = kind;
    public string Details { get; } = details;
}
