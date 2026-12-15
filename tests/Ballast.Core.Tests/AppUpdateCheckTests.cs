using Ballast.Core;
using Xunit;

namespace Ballast.Core.Tests;

public class AppUpdateCheckTests
{
    private static string Release(string tag = "v1.2.0", string url = "https://github.com/chrisdfennell/ballast-windows/releases/tag/v1.2.0",
        bool draft = false, bool prerelease = false) =>
        $$"""{"tag_name":"{{tag}}","html_url":"{{url}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}}}""";

    [Fact]
    public void ParsesReleaseTag()
    {
        var release = AppUpdateCheck.ParseLatest(Release());
        Assert.NotNull(release);
        Assert.Equal(new Version(1, 2, 0), release.Version);
        Assert.Equal("v1.2.0", release.Tag);
        Assert.Equal(new Uri("https://github.com/chrisdfennell/ballast-windows/releases/tag/v1.2.0"), release.PageUrl);
        Assert.Equal(new Version(1, 3, 1), AppUpdateCheck.ParseLatest(Release(tag: "1.3.1"))?.Version);
    }

    [Fact]
    public void IgnoresPrerelease() => Assert.Null(AppUpdateCheck.ParseLatest(Release(prerelease: true)));

    [Fact]
    public void IgnoresDraft() => Assert.Null(AppUpdateCheck.ParseLatest(Release(draft: true)));

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"html_url":"https://github.com/x"}""")]
    [InlineData("""{"tag_name":"v1.2.0"}""")]
    [InlineData("""{"tag_name":"latest","html_url":"https://github.com/x"}""")]
    [InlineData("""{"tag_name":12,"html_url":"https://github.com/x"}""")]
    public void BadJsonIsNull(string json) => Assert.Null(AppUpdateCheck.ParseLatest(json));

    [Theory]
    [InlineData("https://evil.example/ballast.exe")]
    [InlineData("http://github.com/chrisdfennell/ballast-windows/releases")]
    [InlineData("https://github.com.evil.example/x")]
    [InlineData("https://user@github.com/x")]
    [InlineData("/releases/tag/v1.2.0")]
    public void ForeignUrlIsNull(string url) => Assert.Null(AppUpdateCheck.ParseLatest(Release(url: url)));

    [Fact]
    public void RebuildsSavedRelease()
    {
        const string page = "https://github.com/chrisdfennell/ballast-windows/releases/tag/v1.2.0";
        Assert.Equal(new AppRelease(new Version(1, 2, 0), "v1.2.0", new Uri(page)), AppUpdateCheck.Create("v1.2.0", page));
        Assert.Null(AppUpdateCheck.Create("", ""));          // nothing saved yet
        Assert.Null(AppUpdateCheck.Create("v1.2.0", ""));
        Assert.Null(AppUpdateCheck.Create("v1.2.0", "https://evil.example/x")); // a hand-edited settings file
    }

    [Fact]
    public void IsNewerIgnoresRevision()
    {
        AppRelease Latest(string v) => AppUpdateCheck.ParseLatest(Release(tag: v))!;
        Assert.False(AppUpdateCheck.IsNewer(new Version(1, 1, 0, 0), Latest("1.1.0")));
        Assert.True(AppUpdateCheck.IsNewer(new Version(1, 1, 0, 0), Latest("1.2.0")));
        Assert.False(AppUpdateCheck.IsNewer(new Version(1, 3, 0), Latest("1.2.0")));
    }
}
