using Xunit.Abstractions;
using static Microsoft.Playwright.Assertions;

namespace Talewright.Player.E2E.Tests;

public sealed class PublishedThemeFactAttribute : FactAttribute
{
    public PublishedThemeFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("TALEWRIGHT_PUBLISHED_TITLE") != "Published theme fixture")
            Skip = "Requires the published theme fixture under the standalone browser host.";
    }
}

[Trait("Artifact", "Standalone")]
public sealed class PublishedThemeTests(WebHostFixture host, ITestOutputHelper output) : PlayerTest(host, output)
{
    protected override bool StartsInLibrary => false;

    [PublishedThemeFact]
    public async Task Published_stylesheet_is_applied_from_the_versioned_subpath()
    {
        var paragraph = Page.Locator(".tw-paragraph");
        await Expect(paragraph).ToContainTextAsync("Published theme fixture");
        var stylesheet = Page.Locator("link[data-tw-story-style]");
        await Expect(stylesheet).ToHaveCountAsync(1);
        var href = await stylesheet.GetAttributeAsync("href");
        Assert.NotNull(href);
        Assert.StartsWith("blob:", href);
        var resources = await Page.EvaluateAsync<string[]>(
            "() => performance.getEntriesByType('resource').map(entry => entry.name)");
        var stylesheetRequest = Assert.Single(resources.Select(url => new Uri(url)), uri =>
            uri.AbsolutePath.EndsWith("/story/themes/published.css", StringComparison.Ordinal));
        Assert.StartsWith(new Uri(new Uri(BaseUrl), "story/themes/published.css").AbsoluteUri,
            stylesheetRequest.AbsoluteUri);
        Assert.Matches(@"^\?v=[A-F0-9]{64}$", stylesheetRequest.Query);
        Assert.Equal("rgb(12, 34, 56)",
            await paragraph.EvaluateAsync<string>("element => getComputedStyle(element).color"));
    }
}
