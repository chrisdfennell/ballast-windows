// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/HostResolver.swift.

using System.Net.Sockets;

namespace Ballast.Core;

/// <summary>Which hostname to build service URLs from.</summary>
public sealed record HostSelection(string Host, bool IsRemote);

/// <summary>
/// Chooses between the LAN hostname and a remote one (typically a Tailscale
/// name) based on what actually answers, so the same menu works at home and away.
/// </summary>
public sealed class HostResolver(string lanHost, string remoteHost, int port = 22)
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(1);

    public async Task<HostSelection?> ResolveAsync()
    {
        var lan = lanHost.Trim();
        var remote = remoteHost.Trim();

        if (lan.Length == 0) return remote.Length == 0 ? null : new HostSelection(remote, true);
        if (remote.Length == 0) return new HostSelection(lan, false);

        if (await TcpProbe.CanConnectAsync(lan, port, Timeout).ConfigureAwait(false)) return new HostSelection(lan, false);
        if (await TcpProbe.CanConnectAsync(remote, port, Timeout).ConfigureAwait(false)) return new HostSelection(remote, true);
        // Nothing answered. Keep the LAN name so rows still render a URL.
        return new HostSelection(lan, false);
    }
}

public static class TcpProbe
{
    /// <summary>True if a TCP connection can be established within the timeout.</summary>
    public static async Task<bool> CanConnectAsync(string host, int port, TimeSpan timeout)
    {
        if (port is <= 0 or > 65535) return false;
        using var client = new TcpClient();
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
