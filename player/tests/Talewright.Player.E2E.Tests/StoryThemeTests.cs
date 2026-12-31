using Microsoft.Playwright;
using Talewright.Talemark.Compilation;
using Talewright.Testing;
using Xunit.Abstractions;
using static Microsoft.Playwright.Assertions;

namespace Talewright.Player.E2E.Tests;

public sealed class StoryThemeTests(WebHostFixture host, ITestOutputHelper output) : PlayerTest(host, output)
{
    [Fact]
    [Trait("Host", "Browser")]
    public async Task Replacing_stories_applies_ordered_theme_and_cleans_up_old_styles()
    {
        await TrackCssBlobUrlsAsync();

        await UploadThemeAsync("theme-a.zip", ThemedStory("theme-a", "Theme A",
            [("first.css", ":root { --tw-story-test-color: red; } .tw-paragraph { color: var(--tw-story-test-color); }"),
             ("last.css", ":root { --tw-story-test-color: blue; } .tw-paragraph { color: var(--tw-story-test-color); }")]));
        var firstUrls = await StoryStyleUrlsAsync(2);
        Assert.Equal(2, firstUrls.Length);
        Assert.Equal("rgb(0, 0, 255)", await ParagraphColorAsync());

        await Library();
        await UploadThemeAsync("theme-b.zip", ThemedStory("theme-b", "Theme B",
            [("theme.css", ":root { --tw-story-test-color: green; } .tw-paragraph { color: var(--tw-story-test-color); }")]));
        var secondUrls = await StoryStyleUrlsAsync(1);
        Assert.Single(secondUrls);
        Assert.DoesNotContain(secondUrls[0], firstUrls);
        Assert.Equal("rgb(0, 128, 0)", await ParagraphColorAsync());

        await Library();
        await UploadThemeAsync("plain.zip", PlainStory("plain", "Plain story"));
        await Expect(Page.Locator("link[data-tw-story-style]")).ToHaveCountAsync(0);
        Assert.Equal("", await Page.EvaluateAsync<string>(
            "getComputedStyle(document.documentElement).getPropertyValue('--tw-story-test-color').trim()"));
        Assert.Equal(3, await Page.EvaluateAsync<int>("window.__twCssBlobs.length"));
        Assert.Equal(3, await Page.EvaluateAsync<int>("window.__twRevokedCssBlobs.length"));
    }

    [Fact]
    [Trait("Host", "Browser")]
    public async Task Replacing_a_story_revokes_its_css_background_image_blob()
    {
        await Page.EvaluateAsync("""
            () => {
                window.revokedThemeUrls = [];
                const revoke = URL.revokeObjectURL.bind(URL);
                URL.revokeObjectURL = url => { window.revokedThemeUrls.push(url); revoke(url); };
            }
            """);
        using var themed = new ImageStoryFiles();
        themed.AddBackgroundTheme();
        await UploadBytes("background.zip", themed.Zip());
        await ResolveAutosavePromptAsync(resumeAutosave: false);
        var paragraph = Page.Locator(".tw-paragraph");
        await Expect(paragraph).ToHaveCSSAsync("background-color", "rgb(255, 0, 255)");
        var url = await paragraph.EvaluateAsync<string>("""
            async element => {
                const url = getComputedStyle(element).backgroundImage.match(/^url\("(blob:[^"]+)"\)$/)[1];
                const image = new Image();
                image.src = url;
                await image.decode();
                return url;
            }
            """);

        await Library();
        await UploadThemeAsync("plain.zip", PlainStory("plain", "Plain story"));

        await Page.WaitForFunctionAsync("url => window.revokedThemeUrls.includes(url)", url);
    }

    [Fact]
    [Trait("Host", "Browser")]
    public async Task Zip_upload_applies_a_declared_story_theme()
    {
        await UploadThemeAsync("zip-theme.zip", ThemedStory("zip-theme", "ZIP theme",
            [("theme.css", ":root { --tw-story-test-color: purple; } .tw-paragraph { color: var(--tw-story-test-color); }")]));

        await Expect(Page.Locator("link[data-tw-story-style]")).ToHaveCountAsync(1);
        Assert.Equal("rgb(128, 0, 128)", await ParagraphColorAsync());
    }

    [Fact]
    [Trait("Host", "Browser")]
    public async Task Zip_upload_never_runs_story_scripts_but_applies_the_theme_and_explains_why()
    {
        await TrackScriptBlobUrlsAsync();
        var faker = new ManifestFaker("scripted", "Scripted story", "start");
        faker.Character("player", "Tester");
        await UploadThemeAsync("zip-theme.zip", TestArchives.Create(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = faker.Build() +
                "\ntheme:\n  stylesheets:\n    - theme.css\nscripts:\n  - scripts/hook.js\n",
            ["main.tale"] = "=== start\nZIP theme.\n-> END",
            ["theme.css"] = ".tw-paragraph { color: rgb(128, 0, 128); }",
            ["scripts/hook.js"] = "window.__twScriptRan = true;\nexport function mount() { window.__twScriptRan = true; }",
        }));

        await Expect(Page.Locator(".tw-script-notice"))
            .ToHaveTextAsync("This story includes custom scripts that only run in published games.");
        Assert.Equal("rgb(128, 0, 128)", await ParagraphColorAsync());
        await Expect(Page.Locator("[data-tw-story-script]")).ToHaveCountAsync(0);
        Assert.False(await Page.EvaluateAsync<bool>("window.__twScriptRan === true"));
        Assert.Equal(0, await Page.EvaluateAsync<int>("window.__twScriptBlobs"));

        await Library();
        await UploadThemeAsync("plain.zip", PlainStory("plain", "Plain story"));
        await Expect(Page.Locator(".tw-script-notice")).ToHaveCountAsync(0);
    }

    [Fact]
    [Trait("Host", "Browser")]
    public async Task Stylesheet_owners_only_replace_and_remove_their_own_links()
    {
        var results = await Page.EvaluateAsync<string[]>("""
        async () => {
            const url = new URL("./_content/Talewright.Player/StoryStylesheetOwner.js", document.baseURI).href;
            const { replace, clear } = await import(url);
            const first = URL.createObjectURL(new Blob([":root {}"], { type: "text/css" }));
            const second = URL.createObjectURL(new Blob([":root {}"], { type: "text/css" }));
            const owners = () => Array.from(document.querySelectorAll("link[data-tw-story-style]"))
                .map(link => link.dataset.twStoryStyleOwner).sort();
            try {
                await replace("test-owner-first", [first]);
                await replace("test-owner-second", [second]);
                const both = owners().join(",");
                clear("test-owner-first");
                const remaining = owners().join(",");
                clear("test-owner-second");
                return [both, remaining, owners().join(",")];
            } finally {
                clear("test-owner-first");
                clear("test-owner-second");
                URL.revokeObjectURL(first);
                URL.revokeObjectURL(second);
            }
        }
        """);

        Assert.Equal(["test-owner-first,test-owner-second", "test-owner-second", ""], results);
    }

    private async Task UploadThemeAsync(string filename, byte[] archive)
    {
        await UploadBytes(filename, archive);
        await ResolveAutosavePromptAsync(resumeAutosave: false);
        await Expect(Page.Locator(".tw-paragraph")).ToContainTextAsync(filename switch
        {
            "theme-a.zip" => "Theme A",
            "theme-b.zip" => "Theme B",
            "plain.zip" => "Plain story",
            _ => "ZIP theme",
        });
    }

    private async Task<string[]> StoryStyleUrlsAsync(int expectedCount)
    {
        var links = Page.Locator("link[data-tw-story-style]");
        await Expect(links).ToHaveCountAsync(expectedCount);
        return await links.EvaluateAllAsync<string[]>("items => items.map(link => link.href)");
    }

    private Task<string> ParagraphColorAsync() =>
        Page.Locator(".tw-paragraph").First.EvaluateAsync<string>("element => getComputedStyle(element).color");

    private async Task TrackScriptBlobUrlsAsync()
    {
        await Page.EvaluateAsync("""
        () => {
            window.__twScriptBlobs = 0;
            const create = URL.createObjectURL.bind(URL);
            URL.createObjectURL = blob => {
                if (blob.type === 'text/javascript') window.__twScriptBlobs++;
                return create(blob);
            };
        }
        """);
    }

    private async Task TrackCssBlobUrlsAsync()
    {
        await Page.EvaluateAsync("""
        () => {
            window.__twCssBlobs = [];
            window.__twRevokedCssBlobs = [];
            const create = URL.createObjectURL.bind(URL);
            URL.createObjectURL = blob => {
                const url = create(blob);
                if (blob.type === 'text/css') window.__twCssBlobs.push(url);
                return url;
            };
            const revoke = URL.revokeObjectURL.bind(URL);
            URL.revokeObjectURL = url => {
                if (window.__twCssBlobs.includes(url)) window.__twRevokedCssBlobs.push(url);
                revoke(url);
            };
        }
        """);
    }

    private static byte[] ThemedStory(string id, string title, (string Path, string Css)[] stylesheets)
    {
        var faker = new ManifestFaker(id, title, "start");
        faker.Character("player", "Tester");
        var manifest = faker.Build() + "\ntheme:\n  stylesheets:\n" +
            string.Join('\n', stylesheets.Select(sheet => $"    - {sheet.Path}"));
        return TestArchives.Create(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest,
            ["main.tale"] = $"=== start\n{title}.\n-> END",
        }.Concat(stylesheets.Select(sheet => new KeyValuePair<string, string>(sheet.Path, sheet.Css))));
    }

    private static byte[] PlainStory(string id, string title)
    {
        var faker = new ManifestFaker(id, title, "start");
        faker.Character("player", "Tester");
        return TestArchives.Create(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = faker.Build(),
            ["main.tale"] = $"=== start\n{title}.\n-> END",
        });
    }
}
