// Ballast for Windows — GPL-3.0.
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace Ballast.Core.Setup;

/// <summary>
/// Signs in to the NAS with SSH.NET, which can take the password from the wizard's password box;
/// Windows' ssh.exe only takes one typed into a console. Setup is the only user: a refresh never comes here.
/// </summary>
public sealed class SshNetConnector : INasConnector
{
    public async Task<INasSession> ConnectAsync(string host, int port, string user, string password,
        IReadOnlyList<string> preferredHostKeyTypes, Func<HostKeyInfo, Task<bool>> acceptHostKey, CancellationToken ct)
    {
        // No ConfigureAwait(false) here: acceptHostKey ends in a question to the user, and is promised on the caller's context.
        // The first connection only looks at the host key and carries no password. SSH.NET gives the key
        // exchange 10 seconds in all (ConnectionInfo.Timeout), and a person asked "is this your NAS?" needs longer.
        HostKeyInfo? shown = null;
        try
        {
            using var noPassword = new NoneAuthenticationMethod(user);
            using var look = new SshClient(NewConnectionInfo(host, port, user, preferredHostKeyTypes, noPassword));
            look.HostKeyReceived += (_, e) =>
            {
                shown = HostKeyInfo.From(e.HostKeyName, e.HostKey);
                e.CanTrust = false;
            };
            await Task.Run(() => look.ConnectAsync(ct), ct);
        }
        catch (Exception e) when (shown is null)
        {
            throw Map(e, host);
        }
        catch
        {
            // Expected: refusing the key is what ends the first connection.
        }
        if (ct.IsCancellationRequested) throw Map(new OperationCanceledException(ct), host);
        var key = shown ?? throw Map(new InvalidOperationException("The NAS showed no host key."), host);

        if (!await acceptHostKey(key)) throw INasConnector.HostKeyRejected(host);

        // The second connection signs in, and only to the key that was just accepted.
        var methods = PasswordMethods(user, password);
        var client = new SshClient(NewConnectionInfo(host, port, user, preferredHostKeyTypes, methods))
        {
            // The session can sit idle while the user pastes the key into the NAS's own settings.
            KeepAliveInterval = TimeSpan.FromSeconds(15),
        };
        var sameKey = true;
        client.HostKeyReceived += (_, e) => e.CanTrust = sameKey = Convert.ToBase64String(e.HostKey) == key.Base64;
        try
        {
            await Task.Run(() => client.ConnectAsync(ct), ct);
        }
        catch (Exception e)
        {
            Close(client, methods);
            throw sameKey ? Map(e, host) : new SetupException(SetupErrorKind.HostKeyMismatch,
                $"{host} showed a different fingerprint the second time Ballast connected, so setup stopped. If this happens again, something else on your network may be answering in your NAS's place.");
        }
        return new Session(client, methods, host);
    }

    /// <summary>
    /// <paramref name="available"/> with the algorithms for the key types known_hosts already lists moved
    /// to the front, in known_hosts' order. The NAS answers with the first one it has, so a known NAS shows
    /// the key this PC knows and doesn't look changed because it has a second key of another type.
    /// </summary>
    public static IReadOnlyList<string> OrderHostKeyAlgorithms(IEnumerable<string> available, IReadOnlyList<string> preferred)
    {
        var all = available.ToList();
        // known_hosts says ssh-rsa for an RSA key, whichever signature SSH.NET and the NAS agree on for it.
        var first = preferred.SelectMany(type => type == "ssh-rsa" ? ["rsa-sha2-512", "rsa-sha2-256", "ssh-rsa"] : new[] { type })
            .Where(all.Contains).Distinct().ToList();
        return [.. first, .. all.Except(first)];
    }

    /// <summary>The password, offered both ways a NAS may ask for it: QNAP and some others only ask as a question (keyboard-interactive).</summary>
    internal static AuthenticationMethod[] PasswordMethods(string user, string password)
    {
        var asked = new KeyboardInteractiveAuthenticationMethod(user);
        asked.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts) prompt.Response = password;
        };
        return [new PasswordAuthenticationMethod(user, password), asked];
    }

    internal static ConnectionInfo NewConnectionInfo(string host, int port, string user,
        IReadOnlyList<string> preferredHostKeyTypes, params AuthenticationMethod[] methods)
    {
        var info = new ConnectionInfo(host, port, user, methods) { Timeout = TimeSpan.FromSeconds(10) };
        var order = OrderHostKeyAlgorithms(info.HostKeyAlgorithms.Keys, preferredHostKeyTypes);
        for (var i = 0; i < order.Count; i++) info.HostKeyAlgorithms.SetPosition(order[i], i);
        return info;
    }

    /// <summary>SSH.NET's errors as the sentences the wizard shows. The details never hold the password: SSH.NET doesn't put it in a message.</summary>
    internal static SetupException Map(Exception e, string host)
    {
        var details = $"{e.GetType().Name}: {e.Message}";
        var notAllowed = new SetupException(SetupErrorKind.SshNotAllowed,
            // The runner puts in where this kind of NAS allows it (SetupPlan.SshNotAllowedText).
            $"SSH sign-in with a password isn't allowed for this account on {host}.",
            details);
        return e switch
        {
            SetupException known => known,
            OperationCanceledException => new(SetupErrorKind.Canceled, "Setup was canceled."),
            SocketException { SocketErrorCode: SocketError.ConnectionRefused } =>
                new(SetupErrorKind.SshOff, $"{host} answered, but SSH is off. Turn it on (page 3) and try again.", details),
            // No such name, no route, no answer in time.
            SocketException or SshOperationTimeoutException =>
                new(SetupErrorKind.Unreachable, $"Can't reach {host}. Check the address, and that this PC is on the same network.", details),
            // The NAS takes no password at all for this account, only a key.
            SshAuthenticationException when e.Message.StartsWith("No suitable authentication method", StringComparison.Ordinal) => notAllowed,
            SshAuthenticationException => INasConnector.WrongPassword(details),
            SshConnectionException { DisconnectReason: DisconnectReason.NoMoreAuthenticationMethodsAvailable } => notAllowed,
            // A protocol error has many causes; only one that the NAS says is about signing in counts.
            SshConnectionException { DisconnectReason: DisconnectReason.ProtocolError } when e.Message.Contains("authentication", StringComparison.OrdinalIgnoreCase) => notAllowed,
            _ => new(SetupErrorKind.Other, $"The SSH connection to {host} failed.", details),
        };
    }

    /// <summary>
    /// The command with nothing as its standard input (/dev/null). SSH.NET 2026.0.1 tells the NAS that the
    /// input has ended only after it sent at least one byte, so with nothing to send, a command that reads
    /// its input would wait forever. The shell closes it instead.
    /// </summary>
    internal static string WithNoInput(string command) => $"{{ {command}\n}} </dev/null";

    private static void Close(SshClient client, AuthenticationMethod[] methods)
    {
        // Closing must never hide the error that led here, or the result of a setup that worked.
        try { client.Dispose(); } catch { }
        foreach (var method in methods) (method as IDisposable)?.Dispose();
    }

    private sealed class Session(SshClient client, AuthenticationMethod[] methods, string host) : INasSession
    {
        public async Task<(int Exit, string Out, string Err)> RunAsync(string command, string? stdin, CancellationToken ct)
        {
            try
            {
                // On a pool thread: SSH.NET opens the channel and sends with calls that block.
                return await Task.Run(async () =>
                {
                    var input = string.IsNullOrEmpty(stdin) ? null : new UTF8Encoding(false).GetBytes(stdin);
                    using var run = client.CreateCommand(input is null ? WithNoInput(command) : command);
                    var ended = run.ExecuteAsync(ct);
                    // Not awaited when writing the input is canceled: its own error then mustn't surface as unobserved.
                    _ = ended.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    if (input is not null)
                    {
                        try
                        {
                            // Closing the stream ends the command's input, so sudo given a wrong password
                            // fails at once instead of waiting for another.
                            using var stream = run.CreateInputStream();
                            stream.Write(input);
                        }
                        catch (Exception e) when (e is not OperationCanceledException)
                        {
                            // The command ended before it read its input. Its exit code and output say why.
                        }
                    }
                    await ended.ConfigureAwait(false);
                    return (run.ExitStatus ?? -1, run.Result, run.Error);
                }, ct);
            }
            catch (Exception e)
            {
                throw Map(e, host);
            }
        }

        public ValueTask DisposeAsync()
        {
            Close(client, methods);
            return ValueTask.CompletedTask;
        }
    }
}
