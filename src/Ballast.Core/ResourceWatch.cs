// Ballast for Windows — GPL-3.0.

using System.Globalization;

namespace Ballast.Core;

/// <summary>
/// When to read the NAS's disks, and which full ones to tell the user about: each mount once,
/// then again only after it has dropped <see cref="RearmPoints"/> below the threshold.
/// </summary>
public sealed class DiskWatch
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    public const int RearmPoints = 5;

    private DateTimeOffset _lastCheck = DateTimeOffset.MinValue;
    private IReadOnlyList<DiskUsage> _disks = [];
    private readonly HashSet<string> _notified = [];

    /// <summary>True, and the clock restarted, when a check is due. A failed check waits its turn too.</summary>
    public bool TryBegin(DateTimeOffset now)
    {
        if (now - _lastCheck < Interval) return false;
        _lastCheck = now;
        return true;
    }

    /// <summary>Takes a new reading; returns the mounts that have just become full enough to notify about.</summary>
    public IReadOnlyList<DiskUsage> Update(IReadOnlyList<DiskUsage> disks, int thresholdPercent)
    {
        _disks = disks;
        var fresh = new List<DiskUsage>();
        foreach (var d in disks)
        {
            var percent = d.Fraction * 100;
            if (percent >= thresholdPercent) { if (_notified.Add(d.Mount)) fresh.Add(d); }
            else if (percent < thresholdPercent - RearmPoints) _notified.Remove(d.Mount);
        }
        return fresh;
    }

    /// <summary>The filesystems at or over the threshold in the last reading, for the popup's banner.</summary>
    public IReadOnlyList<DiskUsage> Full(int thresholdPercent) => _disks.Where(d => d.Fraction * 100 >= thresholdPercent).ToList();
}

/// <summary>
/// A fetch whose failure shows nothing: null on any error, each kind of error reported once.
/// For extras like stats and disk, where an older agent answering <c>usage:</c> is no reason for a banner.
/// </summary>
public sealed class QuietFetch(Action<BallastException> report)
{
    private readonly HashSet<BallastErrorKind> _reported = [];

    public async Task<T?> RunAsync<T>(Func<Task<T>> fetch) where T : class
    {
        try { return await fetch(); }
        catch (Exception e)
        {
            var error = e as BallastException ?? new BallastException(BallastErrorKind.AgentFailed, e.Message, -1, e);
            if (_reported.Add(error.Kind)) report(error);
            return null;
        }
    }
}

public static class ByteSize
{
    /// <summary>As Explorer writes sizes: binary units, one decimal below 10. <c>412 MB</c>, <c>1.5 GB</c>.</summary>
    public static string Format(long bytes)
    {
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        if (bytes < 1024) return $"{bytes} bytes";
        double value = bytes;
        var unit = -1;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return (value < 10 ? value.ToString("0.0", CultureInfo.InvariantCulture) : Math.Round(value).ToString(CultureInfo.InvariantCulture)) + " " + units[unit];
    }
}
