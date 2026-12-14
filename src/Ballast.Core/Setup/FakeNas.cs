// Ballast for Windows — GPL-3.0.
using System.Text;

namespace Ballast.Core.Setup;

/// <summary>
/// A NAS that isn't there, for demo mode and the tests. It accepts any user name and password
/// (or none, with <paramref name="wrongPassword"/>), answers the commands setup sends, and
/// keeps a record of each one with its standard input.
/// </summary>
public sealed class FakeNasConnector(bool wrongPassword = false) : INasConnector
{
    /// <summary>The key this NAS shows at sign-in.</summary>
    public HostKeyInfo HostKey { get; init; } = HostKeyInfo.From("ssh-ed25519", Encoding.ASCII.GetBytes("the demo NAS's host key"));

    /// <summary>True when Docker only answers root here, so the agent's check fails without sudo.</summary>
    public bool DockerNeedsSudo { get; init; }

    /// <summary>True when this account may use sudo without typing a password.</summary>
    public bool PasswordlessSudo { get; init; }

    /// <summary>How long signing in and each command take. Demo mode sets it, so the steps can be watched.</summary>
    public TimeSpan Delay { get; init; }

    /// <summary>Answers a command in place of the built-in answer; null leaves it to the built-in one.</summary>
    public Func<string, string?, (int Exit, string Out, string Err)?>? Respond { get; init; }

    /// <summary>True when install-key.sh's sshd restart ends the session it ran in, as DSM's may.</summary>
    public bool SshdRestartEndsSessions { get; init; }

    /// <summary>Every command sent so far, with what it got as standard input.</summary>
    public List<(string Command, string? Stdin)> Commands { get; } = [];

    /// <summary>Every command that ran to its end, in order.</summary>
    public List<string> Completed { get; } = [];

    /// <summary>How many times the password was accepted.</summary>
    public int SignIns { get; private set; }

    /// <summary>The key types the last sign-in asked for first.</summary>
    public IReadOnlyList<string> PreferredHostKeyTypes { get; private set; } = [];

    /// <summary>True once the session of the last sign-in was closed.</summary>
    public bool Disposed { get; private set; }

    public async Task<INasSession> ConnectAsync(string host, int port, string user, string password,
        IReadOnlyList<string> preferredHostKeyTypes, Func<HostKeyInfo, Task<bool>> acceptHostKey, CancellationToken ct)
    {
        await Task.Delay(Delay, ct);
        PreferredHostKeyTypes = preferredHostKeyTypes;
        // The host key comes before the password, as in a real sign-in.
        if (!await acceptHostKey(HostKey)) throw INasConnector.HostKeyRejected(host);
        if (wrongPassword) throw INasConnector.WrongPassword();
        SignIns++;
        Disposed = false;
        return new Session(this);
    }

    private sealed class Session(FakeNasConnector nas) : INasSession
    {
        private bool _ended;

        public async Task<(int Exit, string Out, string Err)> RunAsync(string command, string? stdin, CancellationToken ct)
        {
            if (_ended)
                throw new SetupException(SetupErrorKind.Other, "The SSH connection to the NAS failed.",
                    "SshConnectionException: An established connection was aborted by the server.");
            nas.Commands.Add((command, stdin));
            var answer = nas.Respond?.Invoke(command, stdin) ?? command switch
            {
                // The agent's own check, sent with nothing installed and without sudo.
                "sh -s -- check" when nas.DockerNeedsSudo => (4, "#ballast 1\ndocker-path /usr/bin/docker\n", "ballast: docker-unavailable\n"),
                "sudo -n true" when !nas.PasswordlessSudo => (1, "", "sudo: a password is required\n"),
                _ => (0, "", ""),
            };
            // After the answer is picked, so a test can cancel from inside Respond, in the middle of a command.
            await Task.Delay(nas.Delay, ct);
            nas.Completed.Add(command);
            _ended = nas.SshdRestartEndsSessions && command.Contains("install-key.sh");
            return answer;
        }

        public ValueTask DisposeAsync()
        {
            nas.Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// This PC's side of setup without ssh-keygen, ssh-keyscan or any file: the key is a fixed
/// sample, and "known_hosts" is a list in memory.
/// </summary>
public sealed class FakeLocalSsh : ILocalSsh
{
    /// <summary>The public key every run returns. It has the shape of a real one, and no private half.</summary>
    public const string PublicKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIDemoKeyDemoKeyDemoKeyDemoKeyDemoKeyDemoKeyD ballast";

    /// <summary>What known_hosts says about a host that <see cref="TrustHostAsync"/> hasn't added.</summary>
    public HostKeyStatus Status { get; init; } = HostKeyStatus.Unknown;

    /// <summary>The key types known_hosts lists for the host.</summary>
    public IReadOnlyList<string> KnownKeyTypes { get; init; } = [];

    /// <summary>Every host key trusted so far.</summary>
    public List<(string Host, int Port, HostKeyInfo Key)> Trusted { get; } = [];

    /// <summary>How long each answer takes. Demo mode sets it, so the steps can be watched.</summary>
    public TimeSpan Delay { get; init; }

    public async Task<string> EnsureKeyAsync(CancellationToken ct)
    {
        await Task.Delay(Delay, ct);
        return PublicKey;
    }

    public async Task<HostKeyStatus> CheckHostAsync(string host, int port, HostKeyInfo key, CancellationToken ct)
    {
        await Task.Delay(Delay, ct);
        return Trusted.Contains((host, port, key)) ? HostKeyStatus.Matches : Status;
    }

    public async Task<IReadOnlyList<string>> KnownKeyTypesAsync(string host, int port, CancellationToken ct)
    {
        await Task.Delay(Delay, ct);
        return KnownKeyTypes;
    }

    public async Task TrustHostAsync(string host, int port, HostKeyInfo seen, CancellationToken ct)
    {
        await Task.Delay(Delay, ct);
        Trusted.Add((host, port, seen));
    }
}
