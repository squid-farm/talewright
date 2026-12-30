using System.Diagnostics;
using Talewright.Testing;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Talewright.Player.E2E.Tests;

[Trait("Host", "Linux")]
[Collection(SerialCollection.Name)]
public sealed class NativeStoryThemeTests(WebHostFixture host, ITestOutputHelper output) : PlayerTest(host, output)
{
    protected override bool AutoStartDesktop => false;

    [Fact]
    public async Task Folder_play_paints_a_background_from_a_relative_css_image()
    {
        using var themed = new ImageStoryFiles();
        themed.AddBackgroundTheme();
        using var stories = new StoryFolders();
        var plain = stories.Create("plain", "Plain story", []);

        await Driver.StartAsync(themed.Root, plain);
        var native = Assert.IsType<NativePlayerDriver>(Driver);
        await Observe(new(null, "CSS background test."));
        await AssertParagraphBackgroundAsync(native, "CSS background test.", [0, 0, 0]);

        await Library();
        await Driver.ClickAsync($"Plain story {plain}");
        await Observe(new(null, "Plain story."));
        await AssertParagraphPixelAsync(native, "Plain story.", pixel =>
            Assert.DoesNotContain(string.Join(',', pixel), new[] { "0,0,0", "255,0,255" }));
    }

    [Fact]
    public async Task Folder_play_replaces_themed_stories_and_clears_styles_for_an_unthemed_story()
    {
        using var stories = new StoryFolders();
        var first = stories.Create("theme-a", "Theme A",
        [
            ("first.css", ".tw-paragraph { background: rgb(255, 0, 0) !important; padding: 20px !important; }"),
            ("last.css", ".tw-paragraph { background: rgb(0, 0, 255) !important; padding: 20px !important; }"),
        ]);
        var second = stories.Create("theme-b", "Theme B",
        [
            ("theme.css", ".tw-paragraph { background: rgb(0, 128, 0) !important; padding: 20px !important; }"),
        ]);
        var plain = stories.Create("plain", "Plain story", []);

        await Driver.StartAsync(first, second, plain);
        var native = Assert.IsType<NativePlayerDriver>(Driver);
        await Observe(new(null, "Theme A."));
        await AssertParagraphBackgroundAsync(native, "Theme A.", [0, 0, 255]);

        await Library();
        await Driver.ClickAsync($"Theme B {second}");
        await Observe(new(null, "Theme B."));
        await AssertParagraphBackgroundAsync(native, "Theme B.", [0, 128, 0]);

        await Library();
        await Driver.ClickAsync($"Plain story {plain}");
        await Observe(new(null, "Plain story."));
        await AssertParagraphPixelAsync(native, "Plain story.", pixel =>
            Assert.DoesNotContain(string.Join(',', pixel), new[] { "255,0,0", "0,0,255", "0,128,0" }));
    }

    private static Task AssertParagraphBackgroundAsync(
        NativePlayerDriver driver, string text, int[] expected) =>
        AssertParagraphPixelAsync(driver, text, pixel => Assert.Equal(expected, pixel));

    private static async Task AssertParagraphPixelAsync(
        NativePlayerDriver driver, string text, Action<int[]> assertion)
    {
        // AT-SPI can expose the new passage before its stylesheet has loaded and painted.
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var paragraph = Assert.Single((await driver.SnapshotAsync()).Descendants(),
                    node => node.Role == "paragraph" && node.Text.Trim() == text);
                Assert.True(paragraph.Bounds.Width > 4 && paragraph.Bounds.Height > 4);
                var x = checked((int)Math.Round(paragraph.Bounds.X + 2));
                var y = checked((int)Math.Round(paragraph.Bounds.Y + 2));
                assertion(await driver.ReadScreenPixelAsync(x, y));
                return;
            }
            catch (XunitException) when (timer.Elapsed < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(100);
            }
        }
    }

    private sealed class StoryFolders : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(), "talewright-story-themes-" + Guid.NewGuid().ToString("N"));

        public string Create(string id, string title, (string Path, string Css)[] stylesheets)
        {
            var path = Path.Combine(_root, id);
            Directory.CreateDirectory(path);
            var faker = new ManifestFaker(id, title, "start");
            faker.Character("player", "Tester");
            var manifest = faker.Build();
            if (stylesheets.Length > 0)
            {
                manifest += "\ntheme:\n  stylesheets:\n" +
                    string.Join('\n', stylesheets.Select(sheet => $"    - {sheet.Path}"));
            }

            File.WriteAllText(Path.Combine(path, "story.talewright.yaml"), manifest);
            File.WriteAllText(Path.Combine(path, "main.tale"), $"=== start\n{title}.\n-> END");
            foreach (var (stylesheet, css) in stylesheets)
            {
                File.WriteAllText(Path.Combine(path, stylesheet), css);
            }

            return path;
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
