// Ballast for Windows — GPL-3.0.
namespace Ballast.Core.Setup;

/// <summary>One signed-in session on the NAS, open for as long as setup runs.</summary>
public interface INasSession : IAsyncDisposable
{
    /// <summary>
    /// Runs one command and waits for it to end. <paramref name="stdin"/> is sent as the command's
    /// standard input, which is then closed (also when it is null), so nothing on the NAS waits for more.
    /// </summary>
    Task<(int Exit, string Out, string Err)> RunAsync(string command, string? stdin, CancellationToken ct);
}

/// <summary>
/// Signs in to the NAS with the password, once, for setup. Everyday refreshes never come here:
/// they use ssh.exe and the key. The fake one stands in for a NAS in demo mode and in tests.
/// </summary>
public interface INasConnector
{
    /// <summary>
    /// Signs in and returns the open session. <paramref name="preferredHostKeyTypes"/> are the key types
    /// known_hosts already lists for this host: the NAS is asked for one of those first, so a NAS this PC
    /// knows shows the key this PC knows. <paramref name="acceptHostKey"/> gets the key the NAS showed,
    /// before the password is sent, and may take as long as a person needs to answer. False stops with
    /// <see cref="SetupErrorKind.HostKeyRejected"/>; what it throws comes out of this call unchanged.
    /// Every other failure is a <see cref="SetupException"/> too.
    /// </summary>
    Task<INasSession> ConnectAsync(string host, int port, string user, string password,
        IReadOnlyList<string> preferredHostKeyTypes, Func<HostKeyInfo, Task<bool>> acceptHostKey, CancellationToken ct);

    /// <summary>What every connector throws when <c>acceptHostKey</c> said no.</summary>
    static SetupException HostKeyRejected(string host) =>
        new(SetupErrorKind.HostKeyRejected, $"{host} wasn't trusted, so setup stopped. Nothing was changed.");

    /// <summary>What every connector throws when the NAS refused the user name and password.</summary>
    static SetupException WrongPassword(string details = "") =>
        new(SetupErrorKind.WrongPassword, "The NAS said no to that user name and password.", details);
}
