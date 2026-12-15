// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/ContainerSource.swift and ProcessRunner.swift.

using System.Diagnostics;
using System.Text;

namespace Ballast.Core;

/// <summary>Result of <c>ballast-agent check</c>, used by Settings to prove the setup works.</summary>
public sealed record AgentCheck(int ProtocolVersion, string DockerPath, string DockerServerVersion, string AgentPath, int EffectiveUid)
{
    public bool RunningAsRoot => EffectiveUid == 0;
}

/// <summary>The only operations that change anything on the NAS.</summary>
public enum ContainerAction { Start, Stop, Restart }

public static class ContainerActionExtensions
{
    public static string Verb(this ContainerAction a) => a switch
    {
        ContainerAction.Start => "Start",
        ContainerAction.Stop => "Stop",
        _ => "Restart",
    };

    public static string Subcommand(this ContainerAction a) => a.Verb().ToLowerInvariant();
}

/// <summary>Where container data comes from.</summary>
public interface IContainerSource
{
    Task<AgentListOutput> FetchAsync();
    Task<AgentCheck> CheckAsync();
    /// <summary>The image each container was created from, keyed by container id.</summary>
    Task<Dictionary<string, ContainerImage>> ImagesAsync();
    Task PerformAsync(ContainerAction action, string container);
    Task<IReadOnlyList<LogLine>> LogsAsync(string container);
    /// <summary>CPU and memory of each running container, keyed by container id.</summary>
    Task<Dictionary<string, ContainerStats>> StatsAsync();
    /// <summary>The filesystems holding Docker's data and the folders bind-mounted into containers.</summary>
    Task<IReadOnlyList<DiskUsage>> DiskAsync();
}

public sealed record ProcessResult(int ExitCode, string Stdout, string Stderr, bool TimedOut, bool LaunchFailed = false);

/// <summary>Runs a short-lived child process with no window and collects its output.</summary>
public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(string executable, IEnumerable<string> arguments, TimeSpan timeout, string? stdin = null)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return new ProcessResult(-1, "", $"could not launch {executable}", false, true);
        }
        catch (Exception ex)
        {
            return new ProcessResult(-1, "", $"could not launch {executable}: {ex.Message}", false, true);
        }

        // Drain both pipes while waiting, so a chatty child can't block on a full pipe.
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            // Never leave stdin open: ssh must not be able to wait on a prompt nobody sees.
            if (stdin is not null)
            {
                // The remote side is a POSIX shell: LF line endings only, no BOM.
                var bytes = new UTF8Encoding(false).GetBytes(stdin.Replace("\r\n", "\n"));
                await process.StandardInput.BaseStream.WriteAsync(bytes).ConfigureAwait(false);
                await process.StandardInput.BaseStream.FlushAsync().ConfigureAwait(false);
            }
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The child exited before reading its input; its stderr will say why.
        }

        var timedOut = false;
        using (var cts = new CancellationTokenSource(timeout))
        {
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                try { await process.WaitForExitAsync().ConfigureAwait(false); } catch { }
            }
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new ProcessResult(timedOut ? -1 : process.ExitCode, stdout, stderr, timedOut);
    }
}
