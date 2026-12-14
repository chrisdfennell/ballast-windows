// Ballast for Windows — GPL-3.0. Ported from Ballast/Core/ImageReference.swift,
// ImageUpdate.swift and RegistryClient.swift.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ballast.Core;

/// <summary>
/// An image reference split into the parts a registry is asked about:
/// <c>lscr.io/linuxserver/sonarr:latest</c> → <c>lscr.io</c>, <c>linuxserver/sonarr</c>, <c>latest</c>.
/// </summary>
public sealed record ImageReference(string Registry, string Repository, string Tag)
{
    public const string DockerHubRegistry = "registry-1.docker.io";
    private static readonly HashSet<string> DockerHubAliases = ["docker.io", "index.docker.io", DockerHubRegistry];

    /// <summary>Null for a reference pinned by digest: it can't move.</summary>
    public static ImageReference? Parse(string reference)
    {
        reference = reference.Trim();
        if (reference.Length == 0 || reference.Contains('@')) return null;

        var components = reference.Split('/').ToList();
        var registry = DockerHubRegistry;
        if (components.Count > 1)
        {
            var first = components[0];
            if (first.Contains('.') || first.Contains(':') || first == "localhost")
            {
                registry = DockerHubAliases.Contains(first) ? DockerHubRegistry : first;
                components.RemoveAt(0);
            }
        }

        var path = string.Join("/", components);
        var tag = "latest";
        var colon = path.LastIndexOf(':');
        if (colon >= 0)
        {
            tag = path[(colon + 1)..];
            path = path[..colon];
        }
        if (path.Length == 0 || tag.Length == 0) return null;

        if (registry == DockerHubRegistry && !path.Contains('/')) path = "library/" + path;
        return new ImageReference(registry, path, tag);
    }

    public bool IsDockerHub => Registry == DockerHubRegistry;

    /// <summary>LinuxServer publishes the same images, with the same digests, to Docker Hub, GitHub and lscr.io.</summary>
    public bool IsLinuxServer => Repository.StartsWith("linuxserver/", StringComparison.Ordinal)
        && (IsDockerHub || Registry is "lscr.io" or "ghcr.io");

    public string? HubRepository => IsDockerHub || IsLinuxServer ? Repository : null;

    /// <summary>Where to read about the image's releases.</summary>
    public Uri? WebUrl
    {
        get
        {
            if (HubRepository is { } hub)
            {
                return hub.StartsWith("library/", StringComparison.Ordinal)
                    ? new Uri($"https://hub.docker.com/_/{hub["library/".Length..]}/tags")
                    : new Uri($"https://hub.docker.com/r/{hub}/tags");
            }
            if (Registry is "ghcr.io" or "lscr.io") return new Uri($"https://ghcr.io/{Repository}");
            return null;
        }
    }

    public string? WebSiteName => HubRepository is not null ? "Docker Hub" : WebUrl is not null ? "GitHub" : null;
}

/// <summary>What a registry currently has under a container's image tag.</summary>
public sealed record RemoteImage(string Digest, string? VersionTag);

public enum ImageUpdateKind { UpToDate, NewVersion, Rebuild, NewImage, Unavailable }

/// <summary>Whether a container is running the image its tag points at now.</summary>
public sealed record ImageUpdateStatus(ImageUpdateKind Kind, string? Running = null, string? Available = null, string? Reason = null)
{
    public static readonly ImageUpdateStatus UpToDate = new(ImageUpdateKind.UpToDate);
    public static readonly ImageUpdateStatus NewImage = new(ImageUpdateKind.NewImage);
    public static ImageUpdateStatus Unavailable(string reason) => new(ImageUpdateKind.Unavailable, Reason: reason);

    /// <summary>Rebuilds deliberately don't count: a release is what you'd go and read about.</summary>
    public bool IsUpdate => Kind is ImageUpdateKind.NewVersion or ImageUpdateKind.NewImage;

    public bool HasNewerImage => Kind is ImageUpdateKind.NewVersion or ImageUpdateKind.NewImage or ImageUpdateKind.Rebuild;

    public const string HowToUpdate =
        "Restarting, or Build in Container Manager, keeps the image already on the NAS. Pull the new image first, then recreate the container.";

    public string Summary => Kind switch
    {
        ImageUpdateKind.UpToDate => "Image is up to date",
        ImageUpdateKind.NewVersion => Running is not null
            ? $"Version {ImageUpdateResolver.AppVersion(Available!)} available — running {ImageUpdateResolver.AppVersion(Running)}"
            : $"Version {ImageUpdateResolver.AppVersion(Available!)} available",
        ImageUpdateKind.Rebuild => $"Rebuilt image available ({Available}), same version",
        ImageUpdateKind.NewImage => "Newer image available",
        _ => $"Can't check for updates: {Reason}",
    };
}

public static class ImageUpdateResolver
{
    /// <summary>
    /// The digest decides whether anything changed at all; versions only decide
    /// how to describe it.
    /// </summary>
    public static ImageUpdateStatus Status(IReadOnlyCollection<string> localDigests, RemoteImage remote, string? runningVersion)
    {
        if (localDigests.Count == 0) return ImageUpdateStatus.Unavailable("built locally, so no registry digest");
        if (localDigests.Contains(remote.Digest)) return ImageUpdateStatus.UpToDate;
        if (remote.VersionTag is not { } available) return ImageUpdateStatus.NewImage;
        if (runningVersion is not null && AppVersion(runningVersion) == AppVersion(available))
            return new ImageUpdateStatus(ImageUpdateKind.Rebuild, Available: available);
        return new ImageUpdateStatus(ImageUpdateKind.NewVersion, runningVersion, available);
    }

    /// <summary>
    /// The app's own version, packaging stripped: <c>4.0.20.3014-ls1</c> → <c>4.0.20.3014</c>,
    /// <c>version-4.0.20.3014</c> → <c>4.0.20.3014</c>, <c>v1.2.3</c> → <c>1.2.3</c>.
    /// </summary>
    public static string AppVersion(string version)
    {
        var result = version.Trim().ToLowerInvariant();
        result = Regex.Replace(result, @"-ls\d+$", "");
        result = Regex.Replace(result, @"^(?:[a-z]+-)+(?=\d|v\d)", "");
        if (result.Length > 1 && result[0] == 'v' && char.IsDigit(result[1])) result = result[1..];
        return result;
    }

    private static readonly string[] ArchitecturePrefixes =
        ["amd64-", "arm64v8-", "arm64-", "arm32v7-", "arm32v6-", "armhf-", "i386-", "ppc64le-", "s390x-", "riscv64-"];

    /// <summary>
    /// Picks the tag that best names a digest. LinuxServer's -lsNNN tags win;
    /// otherwise a plain version over a variant, then the most specific.
    /// </summary>
    public static string? VersionTag(IEnumerable<(string Name, string? Digest)> tags, string digest)
    {
        var candidates = tags
            .Where(t => t.Digest == digest)
            .Select(t => t.Name)
            .Where(name =>
            {
                var lower = name.ToLowerInvariant();
                return lower.Any(char.IsDigit)
                    && !Container.ChannelTags.Contains(lower)
                    && !ArchitecturePrefixes.Any(p => lower.StartsWith(p, StringComparison.Ordinal));
            })
            .ToList();

        var linuxServer = candidates.Where(c => Regex.IsMatch(c, @"-ls\d+$")).ToList();
        if (linuxServer.Count > 0)
            return linuxServer.OrderBy(c => c.Length).ThenBy(c => c, StringComparer.Ordinal).First();

        return candidates
            .OrderByDescending(t => Regex.IsMatch(AppVersion(t), @"^\d+(\.\d+)*$") ? 1 : 0)
            .ThenByDescending(t => AppVersion(t).Length)
            .ThenByDescending(t => t, StringComparer.Ordinal)
            .FirstOrDefault();
    }
}

public enum RegistryErrorKind { Unauthorized, NotFound, BadResponse, NoDigest, Network }

public sealed class RegistryException(RegistryErrorKind kind, string detail = "", int statusCode = 0) : Exception(detail)
{
    public RegistryErrorKind Kind { get; } = kind;
    public int StatusCode { get; } = statusCode;

    public string Reason => Kind switch
    {
        RegistryErrorKind.Unauthorized => "the registry wants a login",
        RegistryErrorKind.NotFound => "the registry doesn't have this tag",
        RegistryErrorKind.BadResponse => $"the registry answered {StatusCode}",
        RegistryErrorKind.NoDigest => "the registry didn't say which image the tag points at",
        _ => Message,
    };
}

/// <summary>A registry lookup's outcome: the remote image, or why there isn't one.</summary>
public sealed record RegistryResult(RemoteImage? Image, RegistryException? Error);

public interface IImageRegistry
{
    Task<string> DigestAsync(ImageReference reference);
    Task<string?> VersionTagAsync(ImageReference reference, string digest);
}

public static class ImageRegistryExtensions
{
    /// <summary>Looks up every reference, a few at a time, naming the version only where the digest isn't already running.</summary>
    public static async Task<Dictionary<ImageReference, RegistryResult>> LookUpAsync(
        this IImageRegistry registry, IReadOnlyDictionary<ImageReference, HashSet<string>> localDigests, int maxConcurrent = 4)
    {
        using var gate = new SemaphoreSlim(maxConcurrent);
        var tasks = localDigests.Select(async pair =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var digest = await registry.DigestAsync(pair.Key).ConfigureAwait(false);
                var version = pair.Value.Contains(digest) ? null : await registry.VersionTagAsync(pair.Key, digest).ConfigureAwait(false);
                return (pair.Key, new RegistryResult(new RemoteImage(digest, version), null));
            }
            catch (RegistryException e) { return (pair.Key, new RegistryResult(null, e)); }
            catch (Exception e) { return (pair.Key, new RegistryResult(null, new RegistryException(RegistryErrorKind.Network, e.Message))); }
            finally { gate.Release(); }
        });
        return (await Task.WhenAll(tasks).ConfigureAwait(false)).ToDictionary(r => r.Key, r => r.Item2);
    }
}

/// <summary>
/// Speaks the registry v2 API anonymously, which is all public images need.
/// Only HEAD requests go to the registry: Docker Hub doesn't count those
/// against its pull rate limit, and the digest is in the response headers.
/// </summary>
public sealed class RegistryClient : IImageRegistry, IDisposable
{
    private readonly HttpClient _http;

    private static readonly string[] ManifestTypes =
    [
        "application/vnd.oci.image.index.v1+json",
        "application/vnd.docker.distribution.manifest.list.v2+json",
        "application/vnd.oci.image.manifest.v1+json",
        "application/vnd.docker.distribution.manifest.v2+json",
    ];

    public RegistryClient(TimeSpan? timeout = null)
    {
        _http = new HttpClient(new SocketsHttpHandler { UseCookies = false }) { Timeout = timeout ?? TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Ballast-Windows/1.0 (update check)");
    }

    public void Dispose() => _http.Dispose();

    public async Task<string> DigestAsync(ImageReference reference)
    {
        var url = new Uri($"https://{reference.Registry}/v2/{reference.Repository}/manifests/{reference.Tag}");

        HttpRequestMessage Request(string? token)
        {
            var request = new HttpRequestMessage(HttpMethod.Head, url);
            foreach (var t in ManifestTypes) request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(t));
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return request;
        }

        var response = await Send(Request(null)).ConfigureAwait(false);
        // Every public registry still wants a token, just not a login: the 401 says where to get one.
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            var challenge = response.Headers.WwwAuthenticate.FirstOrDefault()?.ToString();
            var token = challenge is null ? null : await TokenAsync(challenge, reference.Repository).ConfigureAwait(false);
            if (token is null) throw new RegistryException(RegistryErrorKind.Unauthorized);
            response.Dispose();
            response = await Send(Request(token)).ConfigureAwait(false);
        }

        using (response)
        {
            switch ((int)response.StatusCode)
            {
                case 200: break;
                case 401 or 403: throw new RegistryException(RegistryErrorKind.Unauthorized);
                case 404: throw new RegistryException(RegistryErrorKind.NotFound);
                default: throw new RegistryException(RegistryErrorKind.BadResponse, statusCode: (int)response.StatusCode);
            }
            if (!response.Headers.TryGetValues("Docker-Content-Digest", out var values)
                || values.FirstOrDefault() is not { Length: > 0 } digest)
                throw new RegistryException(RegistryErrorKind.NoDigest);
            return digest;
        }
    }

    public async Task<string?> VersionTagAsync(ImageReference reference, string digest)
    {
        if (reference.HubRepository is not { } repository) return null;
        var parts = repository.Split('/', 2);
        if (parts.Length != 2) return null;
        try
        {
            var url = $"https://hub.docker.com/v2/namespaces/{parts[0]}/repositories/{parts[1]}/tags?page_size=100&ordering=last_updated";
            using var response = await _http.GetAsync(url).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            var tags = doc.RootElement.GetProperty("results").EnumerateArray()
                .Select(t => (t.GetProperty("name").GetString() ?? "",
                              t.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null))
                .ToList();
            return ImageUpdateResolver.VersionTag(tags, digest);
        }
        catch
        {
            return null;
        }
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request)
    {
        try { return await _http.SendAsync(request).ConfigureAwait(false); }
        catch (Exception e) { throw new RegistryException(RegistryErrorKind.Network, e.Message); }
    }

    /// <summary>Follows a <c>Bearer realm="…",service="…",scope="…"</c> challenge to an anonymous pull token.</summary>
    private async Task<string?> TokenAsync(string challenge, string repository)
    {
        var parameters = ChallengeParameters(challenge);
        if (!parameters.TryGetValue("realm", out var realm)) return null;
        var query = new List<string>();
        if (parameters.TryGetValue("service", out var service)) query.Add("service=" + Uri.EscapeDataString(service));
        query.Add("scope=" + Uri.EscapeDataString(parameters.GetValueOrDefault("scope") ?? $"repository:{repository}:pull"));
        var url = realm + (realm.Contains('?') ? "&" : "?") + string.Join("&", query);

        string body;
        try { body = await _http.GetStringAsync(url).ConfigureAwait(false); }
        catch (Exception e) { throw new RegistryException(RegistryErrorKind.Network, e.Message); }
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("token", out var t) && t.GetString() is { } token) return token;
            if (doc.RootElement.TryGetProperty("access_token", out var a)) return a.GetString();
        }
        catch { }
        return null;
    }

    public static Dictionary<string, string> ChallengeParameters(string challenge)
    {
        var result = new Dictionary<string, string>();
        if (!challenge.StartsWith("bearer ", StringComparison.OrdinalIgnoreCase)) return result;
        foreach (Match m in Regex.Matches(challenge["bearer ".Length..], "(\\w+)=\"([^\"]*)\""))
            result[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Value;
        return result;
    }
}

/// <summary>For a store that shouldn't touch the network: tests and previews.</summary>
public sealed class DisabledImageRegistry : IImageRegistry
{
    public Task<string> DigestAsync(ImageReference reference) =>
        throw new RegistryException(RegistryErrorKind.Network, "update checks are disabled");
    public Task<string?> VersionTagAsync(ImageReference reference, string digest) => Task.FromResult<string?>(null);
}
