using Talewright.Player.Diagnostics;
using Talewright.Player.Library;

namespace Talewright.Player.E2E.Tests;

public sealed partial class StoryStylesheetOwnerTests
{
    [Fact]
    public void Scanner_handles_url_and_import_forms_escapes_comments_and_string_contents()
    {
        const string css = """
            /* url(comment.png) @import "ignored.css" */
            .a { background: u\72l(images/parchment\ paper.png); mask: URL( 'images/ink.png' ); }
            .b { content: "url(not-an-asset.png)"; --not-url: myurl(other.png); }
            @\69mport /* comment */ "styles/but\74 ons.css";
            @import url(styles/alternate.css) screen;
            """;

        Assert.Equal(
            [("images/parchment paper.png", StoryCssReferenceKind.Image), ("images/ink.png", StoryCssReferenceKind.Image),
             ("styles/buttons.css", StoryCssReferenceKind.Stylesheet), ("styles/alternate.css", StoryCssReferenceKind.Stylesheet)],
            StoryCssReferences.Scan(css).Select(reference => (reference.Value, reference.Kind)));
    }

    [Fact]
    public async Task Rewrites_nested_imports_and_relative_images_and_releases_all_blob_urls()
    {
        var browser = new Browser();
        var diagnostics = new PlayerDiagnostics();
        await using var owner = new StoryStylesheetOwner(browser);
        await using var story = CreateStory(new Dictionary<string, string>
        {
            ["styles/main.css"] = "@import 'nested/buttons.css' screen; .tw-paragraph { background-image: url(../images/parchment%20paper.png); }",
            ["styles/nested/buttons.css"] = ".tw-choice { background-image: url(../../images/parchment\\20 paper.png); }",
            ["images/parchment paper.png"] = "image-bytes",
        }, ["styles/main.css"], ["images/parchment paper.png"], out var compilation);

        await owner.ApplyAsync(compilation, story, diagnostics);

        var rootUrl = Assert.Single(browser.ActiveLinks);
        var importUrl = Assert.Single(browser.Css.Keys,
            url => url.StartsWith("blob:generated-", StringComparison.Ordinal) && url != rootUrl);
        var imageUrl = Assert.Single(browser.Css, asset => asset.Value == "image-bytes").Key;
        Assert.Contains($"@import \"{importUrl}\" screen;", browser.Css[rootUrl]);
        Assert.Contains($"url(\"{imageUrl}\")", browser.Css[rootUrl]);
        Assert.Contains($"url(\"{imageUrl}\")", browser.Css[importUrl]);
        Assert.DoesNotContain("Load story stylesheet:", diagnostics.CreateReport());
        Assert.Empty(browser.Revoked);

        await owner.ClearAsync(diagnostics);

        Assert.Empty(browser.ActiveLinks);
        Assert.Equal(browser.Css.Keys.Order(StringComparer.Ordinal), browser.Revoked.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("../../../secret.png", "invalid data")]
    [InlineData("%2e%2e/%2e%2e/secret.png", "invalid data")]
    [InlineData("/images/secret.png", "invalid data")]
    [InlineData("../images/missing.png", "not found")]
    [InlineData("../fonts/test.woff2", "font files are not supported yet")]
    public async Task Unresolvable_references_are_reported_and_disabled(string path, string cause)
    {
        var browser = new Browser();
        var diagnostics = new PlayerDiagnostics();
        await using var owner = new StoryStylesheetOwner(browser);
        await using var story = CreateStory(new Dictionary<string, string>
        {
            ["styles/theme.css"] = $".tw-paragraph {{ background: url('{path}'); }}",
        }, ["styles/theme.css"], [], out var compilation);

        await owner.ApplyAsync(compilation, story, diagnostics);

        Assert.Equal(".tw-paragraph { background: url(\"data:,\"); }", browser.Css[Assert.Single(browser.ActiveLinks)]);
        Assert.Contains($"Load story stylesheet: {cause}", diagnostics.CreateReport());
    }

    [Fact]
    public async Task Absolute_data_and_fragment_references_are_left_unchanged()
    {
        const string css = """
            @import "https://example.test/a.css";
            .a { background: url(https://example.test/a.png); }
            .b { background: url(data:image/png;base64,AAAA); }
            .c { background: url(#local-fragment); }
            """;
        var browser = new Browser();
        var diagnostics = new PlayerDiagnostics();
        await using var owner = new StoryStylesheetOwner(browser);
        await using var story = CreateStory([("theme.css", css)], out var compilation);

        await owner.ApplyAsync(compilation, story, diagnostics);

        Assert.Equal(css, browser.Css[Assert.Single(browser.ActiveLinks)]);
        Assert.DoesNotContain("Load story stylesheet:", diagnostics.CreateReport());
    }

    [Theory]
    [InlineData(2, "stylesheet import cycle")]
    [InlineData(19, "stylesheet import depth limit exceeded")]
    public async Task Cyclic_and_over_depth_imports_are_reported_and_disabled(int count, string cause)
    {
        var chain = Enumerable.Range(0, count).ToDictionary(
            index => $"css/{index}.css",
            index => $"@import \"{(index + 1) % count}.css\";");
        var browser = new Browser();
        var diagnostics = new PlayerDiagnostics();
        await using var owner = new StoryStylesheetOwner(browser);
        await using var story = CreateStory(chain, ["css/0.css"], [], out var compilation);

        await owner.ApplyAsync(compilation, story, diagnostics);

        Assert.Contains($"Load story stylesheet: {cause}", diagnostics.CreateReport());
        Assert.Single(browser.Css.Values, css => css == "@import \"data:text/css,\";");
        Assert.Equal(Math.Min(count, 17), browser.Css.Count);
    }
}
