// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/AgentOutput.swift.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ballast.Core;

/// <summary>Decoded output of <c>ballast-agent list</c>.</summary>
public sealed record AgentListOutput(int ProtocolVersion, IReadOnlyList<Container> Containers, IReadOnlyList<string> Warnings);

/// <summary>The image a container was created from, as <c>ballast-agent images</c> reports it.</summary>
public sealed record ContainerImage(string ImageId, IReadOnlyList<string> Digests);

public sealed record LogLine(DateTimeOffset? Time, string Text);

/// <summary>One running container's CPU and memory use, as <c>ballast-agent stats</c> reports it. Zero when docker had no figure.</summary>
public sealed record ContainerStats(string Id, double CpuPercent, long MemoryBytes, long MemoryLimitBytes);

/// <summary>A filesystem holding Docker's data or a bind-mounted folder, as <c>ballast-agent disk</c> reports it.</summary>
public sealed record DiskUsage(string Mount, long SizeBytes, long UsedBytes)
{
    public double Fraction => SizeBytes > 0 ? Math.Clamp((double)UsedBytes / SizeBytes, 0, 1) : 0;
}

public enum AgentParseErrorKind { MissingHeader, UnsupportedProtocol, Truncated, MissingTerminator, BadRecord }

public sealed class AgentParseException(AgentParseErrorKind kind, string message) : Exception(message)
{
    public AgentParseErrorKind Kind { get; } = kind;
}

/// <summary>
/// Decodes the tab-separated, per-field-JSON records emitted by the agent. See
/// <c>nas/ballast-agent</c> for the producing side: a <c>#ballast &lt;version&gt;</c>
/// header, one record per container with 14 tab-separated fields each of which
/// is valid JSON on its own, and an <c>#end &lt;count&gt;</c> terminator.
/// </summary>
public static class AgentOutputParser
{
    public const int SupportedProtocolVersion = 1;
    private const int FieldCount = 14;

    public static AgentListOutput ParseList(string text)
    {
        var (version, warnings, records) = Frame(text);
        var containers = new List<Container>(records.Count);
        for (var i = 0; i < records.Count; i++)
            containers.Add(ParseRecord(records[i], i + 1));
        return new AgentListOutput(version, containers, warnings);
    }

    /// <summary>
    /// Decodes <c>ballast-agent logs</c>: the header, the log lines as docker printed them
    /// (<c>--timestamps</c>), and <c>#end &lt;count&gt;</c>. A log line may itself look like
    /// <c>#end 5</c>, so only the last non-empty line ends the output.
    /// </summary>
    public static IReadOnlyList<LogLine> ParseLogs(string output)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);

        if (lines.Count == 0 || !int.TryParse(lines[0].StartsWith("#ballast ", StringComparison.Ordinal) ? lines[0]["#ballast ".Length..].Trim() : "",
                NumberStyles.Integer, CultureInfo.InvariantCulture, out var version))
            throw new AgentParseException(AgentParseErrorKind.MissingHeader, "missing #ballast header");
        if (version != SupportedProtocolVersion)
            throw new AgentParseException(AgentParseErrorKind.UnsupportedProtocol,
                $"agent speaks protocol {version}; this app supports {SupportedProtocolVersion}");

        var last = lines.Count > 1 ? lines[^1] : "";
        if (!last.StartsWith("#end ", StringComparison.Ordinal)
            || !int.TryParse(last["#end ".Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var declared)
            || declared != lines.Count - 2)
            throw new AgentParseException(AgentParseErrorKind.Truncated, "output was cut off (connection dropped?)");

        var result = new List<LogLine>(declared);
        foreach (var raw in lines.Skip(1).Take(declared))
        {
            var line = raw.Replace("\r", "");
            DateTimeOffset? time = null;
            var stamp = LogTimestamp.Match(line);
            if (stamp.Success && DockerTimestamp.Parse(stamp.Groups[1].Value) is { } t)
            {
                time = t;
                line = line[stamp.Length..];
            }
            result.Add(new LogLine(time, AnsiEscape.Replace(line, "")));
        }
        return result;
    }

    private static readonly Regex LogTimestamp = new(@"^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})) ?", RegexOptions.Compiled);
    // CSI sequences (colors, cursor moves), OSC sequences (titles, links) and the short ones,
    // charset switches like ESC ( B (what tput sgr0 sends) included.
    private static readonly Regex AnsiEscape = new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)?|[ -/]*[0-~])", RegexOptions.Compiled);

    /// <summary>
    /// Decodes <c>ballast-agent images</c> into each container's image, keyed by
    /// container id. A container whose image couldn't be inspected is left out.
    /// </summary>
    public static Dictionary<string, ContainerImage> ParseImages(string text)
    {
        var (_, _, records) = Frame(text);
        var imageOf = new Dictionary<string, string>();
        var digestsOf = new Dictionary<string, List<string>>();

        for (var i = 0; i < records.Count; i++)
        {
            var fields = records[i].Split('\t');
            if (fields.Length != 3)
                throw Bad(i + 1, $"expected 3 fields, found {fields.Length}");
            try
            {
                var kind = DecodeString(fields[0]) ?? "";
                var id = DecodeString(fields[1]) ?? "";
                switch (kind)
                {
                    case "container":
                        imageOf[id] = DecodeString(fields[2]) ?? throw new FormatException("null image id");
                        break;
                    case "image":
                        using (var doc = JsonDocument.Parse(fields[2]))
                        {
                            var seen = new HashSet<string>();
                            var list = new List<string>();
                            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var el in doc.RootElement.EnumerateArray())
                                {
                                    var reference = el.GetString() ?? "";
                                    var at = reference.IndexOf('@');
                                    var digest = at >= 0 ? reference[(at + 1)..] : reference;
                                    if (seen.Add(digest)) list.Add(digest);
                                }
                            }
                            digestsOf[id] = list;
                        }
                        break;
                    default:
                        // Newer agents may add record kinds; skip what isn't ours.
                        continue;
                }
            }
            catch (Exception ex) when (ex is not AgentParseException)
            {
                throw Bad(i + 1, ex.Message);
            }
        }

        var result = new Dictionary<string, ContainerImage>();
        foreach (var (container, imageId) in imageOf)
            if (digestsOf.TryGetValue(imageId, out var digests))
                result[container] = new ContainerImage(imageId, digests);
        return result;
    }

    /// <summary>
    /// Decodes <c>ballast-agent stats</c>: <c>"stat"</c>, the container id, then docker's own CPUPerc
    /// (<c>"3.12%"</c>) and MemUsage (<c>"412MiB / 7.6GiB"</c>). Docker prints <c>--</c> for a container
    /// it has no figure for yet; that reads as zero.
    /// </summary>
    public static Dictionary<string, ContainerStats> ParseStats(string text)
    {
        var result = new Dictionary<string, ContainerStats>();
        foreach (var (fields, line) in Records(text, "stat", 4))
        {
            try
            {
                var id = DecodeString(fields[1]) ?? throw new FormatException("null id");
                var cpu = DecodeString(fields[2]) ?? "";
                // docker's "--" (starting or stopping): no figures at all, so the row shows nothing rather than zeros.
                if (!double.TryParse(cpu.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) continue;
                var memory = (DecodeString(fields[3]) ?? "").Split('/');
                result[id] = new ContainerStats(id, p, Bytes(memory[0]), memory.Length > 1 ? Bytes(memory[1]) : 0);
            }
            catch (Exception ex) when (ex is not AgentParseException) { throw Bad(line, ex.Message); }
        }
        return result;
    }

    /// <summary>Decodes <c>ballast-agent disk</c>: <c>"disk"</c>, the mount point, its size and the bytes used.</summary>
    public static IReadOnlyList<DiskUsage> ParseDisk(string text)
    {
        var result = new List<DiskUsage>();
        foreach (var (fields, line) in Records(text, "disk", 4))
        {
            try
            {
                result.Add(new DiskUsage(DecodeString(fields[1]) ?? throw new FormatException("null mount point"),
                    long.Parse(fields[2], CultureInfo.InvariantCulture), long.Parse(fields[3], CultureInfo.InvariantCulture)));
            }
            catch (Exception ex) when (ex is not AgentParseException) { throw Bad(line, ex.Message); }
        }
        return result;
    }

    /// <summary>The fields of each record of one kind; newer agents may add kinds, which are skipped.</summary>
    private static IEnumerable<(string[] Fields, int Line)> Records(string text, string kind, int fieldCount)
    {
        var (_, _, records) = Frame(text);
        for (var i = 0; i < records.Count; i++)
        {
            var fields = records[i].Split('\t');
            string? recordKind;
            try { recordKind = DecodeString(fields[0]); }
            catch (JsonException ex) { throw Bad(i + 1, ex.Message); }
            if (recordKind != kind) continue;
            if (fields.Length != fieldCount) throw Bad(i + 1, $"expected {fieldCount} fields, found {fields.Length}");
            yield return (fields, i + 1);
        }
    }

    private static readonly Dictionary<string, long> Units = new(StringComparer.Ordinal)
    {
        ["B"] = 1,
        ["KiB"] = 1L << 10,
        ["MiB"] = 1L << 20,
        ["GiB"] = 1L << 30,
        ["TiB"] = 1L << 40,
        ["kB"] = 1_000,
        ["MB"] = 1_000_000,
        ["GB"] = 1_000_000_000,
        ["TB"] = 1_000_000_000_000,
    };

    private static readonly Regex Size = new(@"^([0-9]+(?:\.[0-9]+)?)\s*([A-Za-z]+)$", RegexOptions.Compiled);

    /// <summary>Docker's sizes, <c>412MiB</c> or <c>100kB</c>. <c>--</c> or anything unknown reads as zero.</summary>
    private static long Bytes(string text)
    {
        var m = Size.Match(text.Trim());
        if (!m.Success || !Units.TryGetValue(m.Groups[2].Value, out var unit)) return 0;
        return (long)(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * unit);
    }

    private static (int Version, List<string> Warnings, List<string> Records) Frame(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

        if (lines.Count == 0 || !lines[0].StartsWith("#ballast ", StringComparison.Ordinal))
            throw new AgentParseException(AgentParseErrorKind.MissingHeader, "missing #ballast header");
        if (!int.TryParse(lines[0]["#ballast ".Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version))
            throw new AgentParseException(AgentParseErrorKind.MissingHeader, "missing #ballast header");
        if (version != SupportedProtocolVersion)
            throw new AgentParseException(AgentParseErrorKind.UnsupportedProtocol,
                $"agent speaks protocol {version}; this app supports {SupportedProtocolVersion}");
        lines.RemoveAt(0);

        // The terminator tells "no containers" apart from output cut short by a dropped SSH connection.
        if (lines.Count == 0 || !lines[^1].StartsWith("#end ", StringComparison.Ordinal))
            throw new AgentParseException(AgentParseErrorKind.MissingTerminator, "output ended without #end (connection dropped?)");
        var declared = int.TryParse(lines[^1]["#end ".Length..].Trim(), out var d) ? d : -1;
        lines.RemoveAt(lines.Count - 1);

        var warnings = lines.Where(l => l.StartsWith("#warn ", StringComparison.Ordinal))
                            .Select(l => l["#warn ".Length..]).ToList();
        var records = lines.Where(l => !l.StartsWith('#')).ToList();

        if (declared != records.Count)
            throw new AgentParseException(AgentParseErrorKind.Truncated,
                $"agent declared {declared} records but sent {records.Count}");
        return (version, warnings, records);
    }

    private static Container ParseRecord(string line, int lineNumber)
    {
        var fields = line.Split('\t');
        if (fields.Length != FieldCount)
            throw Bad(lineNumber, $"expected {FieldCount} fields, found {fields.Length}");

        T Field<T>(int index, string label, Func<JsonElement, T> read)
        {
            try
            {
                using var doc = JsonDocument.Parse(fields[index]);
                return read(doc.RootElement);
            }
            catch (Exception ex)
            {
                throw Bad(lineNumber, $"field {index} ({label}): {ex.Message}");
            }
        }

        static string Str(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new FormatException("expected a string");
        static string? OptStr(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : Str(e);

        var rawName = Field(1, "name", Str);
        var portMap = Field(8, "ports", ReadPorts);
        var exposed = Field(9, "exposedPorts", ReadExposed);
        var labels = Field(11, "labels", ReadLabels);

        return new Container
        {
            Id = Field(0, "id", Str),
            Name = rawName.StartsWith('/') ? rawName[1..] : rawName,
            State = DockerStateExtensions.Parse(Field(2, "state", Str)),
            Health = HealthStateExtensions.Parse(Field(3, "health", OptStr)),
            ExitCode = Field(4, "exitCode", e => e.GetInt32()),
            OomKilled = Field(5, "oomKilled", e => e.GetBoolean()),
            RestartCount = Field(6, "restartCount", e => e.GetInt32()),
            Image = Field(7, "image", Str),
            PublishedPorts = portMap,
            ExposedPorts = exposed,
            NetworkMode = Field(10, "networkMode", OptStr) ?? "",
            Labels = labels,
            StartedAt = DockerTimestamp.Parse(Field(12, "startedAt", OptStr)),
            FinishedAt = DockerTimestamp.Parse(Field(13, "finishedAt", OptStr)),
        };
    }

    /// <summary>
    /// Docker's port map looks like <c>{"32400/tcp": [{"HostIp": "0.0.0.0", "HostPort": "32400"}]}</c>,
    /// with a null value for ports that are exposed but not published.
    /// </summary>
    private static List<PortBinding> ReadPorts(JsonElement map)
    {
        var result = new List<PortBinding>();
        if (map.ValueKind == JsonValueKind.Null) return result;
        foreach (var prop in map.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Null) continue;
            var (containerPort, transport) = SplitPortKey(prop.Name);
            foreach (var dto in prop.Value.EnumerateArray())
            {
                var hostIp = dto.GetProperty("HostIp").GetString() ?? "";
                if (!int.TryParse(dto.GetProperty("HostPort").GetString(), out var hostPort)) continue;
                result.Add(new PortBinding(containerPort, transport, hostIp.Length == 0 ? null : hostIp, hostPort));
            }
        }
        return result.OrderBy(b => b.HostPort).ThenBy(b => b.Transport, StringComparer.Ordinal).ToList();
    }

    private static List<int> ReadExposed(JsonElement map)
    {
        if (map.ValueKind == JsonValueKind.Null) return [];
        // Deduplicated: "53/tcp" and "53/udp" are one port as far as a link is concerned.
        return map.EnumerateObject().Select(p => SplitPortKey(p.Name).Port).Distinct().Order().ToList();
    }

    private static Dictionary<string, string> ReadLabels(JsonElement map)
    {
        var result = new Dictionary<string, string>();
        if (map.ValueKind == JsonValueKind.Null) return result;
        foreach (var prop in map.EnumerateObject())
            result[prop.Name] = prop.Value.GetString() ?? "";
        return result;
    }

    /// <summary><c>"32400/tcp"</c> → <c>(32400, "tcp")</c></summary>
    private static (int Port, string Transport) SplitPortKey(string key)
    {
        var slash = key.IndexOf('/');
        var portText = slash >= 0 ? key[..slash] : key;
        var port = int.TryParse(portText, out var p) ? p : 0;
        return (port, slash >= 0 ? key[(slash + 1)..] : "tcp");
    }

    private static string? DecodeString(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Null ? null : doc.RootElement.GetString();
    }

    private static AgentParseException Bad(int line, string reason) =>
        new(AgentParseErrorKind.BadRecord, $"record {line}: {reason}");
}

public static class DockerTimestamp
{
    /// <summary>
    /// Docker uses RFC 3339 with variable fractional-second precision (often
    /// nanoseconds, more than .NET parses), and writes year 1 to mean "never".
    /// </summary>
    public static DateTimeOffset? Parse(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.StartsWith("0001-01-01", StringComparison.Ordinal)) return null;
        // Trim fractional seconds to 7 digits, which DateTimeOffset can hold.
        var m = System.Text.RegularExpressions.Regex.Match(value, @"^(.*T\d{2}:\d{2}:\d{2})(\.\d+)?(Z|[+-]\d{2}:\d{2})$");
        if (m.Success)
        {
            var frac = m.Groups[2].Value;
            if (frac.Length > 8) frac = frac[..8];
            value = m.Groups[1].Value + frac + m.Groups[3].Value;
        }
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var result)
            ? result : null;
    }
}
