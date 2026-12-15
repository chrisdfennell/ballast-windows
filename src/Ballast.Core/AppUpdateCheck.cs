// Ballast for Windows — GPL-3.0.

using System.Net.Http.Headers;
using System.Text.Json;

namespace Ballast.Core;

/// <summary>A published Ballast for Windows release. Version is always Major.Minor.Build.</summary>
public sealed record AppRelease(Version Version, string Tag, Uri PageUrl);

/// <summary>Asks GitHub which Ballast for Windows release is the latest.</summary>
public static class AppUpdateCheck
{
    public const string LatestReleaseUrl = "https://api.github.com/repos/chrisdfennell/ballast-windows/releases/latest";

    /// <summary>Null for drafts, pre-releases, anything unreadable, and a page that isn't on github.com.</summary>
    public static AppRelease? ParseLatest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (IsTrue(root, "draft") || IsTrue(root, "prerelease")) return null;
            if (Text(root, "tag_name") is not { } tag || Text(root, "html_url") is not { } url) return null;
            return Create(tag, url);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A release from its tag and page, as GitHub gives them or as saved in settings; null if either is unusable.</summary>
    public static AppRelease? Create(string tag, string url)
    {
        var number = tag.Length > 1 && tag[0] is 'v' or 'V' ? tag[1..] : tag;
        if (!Version.TryParse(number, out var version)) return null;
        // The link is opened in the browser: only ever a page on github.com.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var page)
            || !page.AbsoluteUri.StartsWith("https://github.com/", StringComparison.Ordinal)) return null;
        return new AppRelease(ThreePart(version), tag, page);
    }

    /// <summary>Assembly versions have four parts; releases are tagged with three.</summary>
    public static bool IsNewer(Version current, AppRelease latest) => ThreePart(latest.Version) > ThreePart(current);

    /// <summary>Any failure, including a 10 s timeout, is null: the check is a nicety, never an error.</summary>
    public static async Task<AppRelease?> FetchLatestAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
            request.Headers.UserAgent.ParseAdd($"Ballast-Windows/{typeof(AppUpdateCheck).Assembly.GetName().Version?.ToString(3)}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return ParseLatest(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
        }
        catch
        {
            return null;
        }
    }

    private static Version ThreePart(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    private static bool IsTrue(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } s ? s : null;
}
