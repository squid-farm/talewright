using System.Text;
using Microsoft.JSInterop;
using Talewright.Player.Diagnostics;
using Talewright.Player.Library;
using Talewright.Talemark.Compilation;
using Talewright.Testing;

namespace Talewright.Player.E2E.Tests;

public sealed partial class StoryStylesheetOwnerTests
{
    private sealed class AssetSource(IReadOnlyDictionary<string, string> assets) : IStoryAssetSource
    {
        public ValueTask<Stream> OpenAsync(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(assets[path])));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Browser : IJSRuntime, IJSObjectReference
    {
        private int _urlCount;
        public List<string[]> Replacements { get; } = [];
        public List<string> Revoked { get; } = [];
        public Dictionary<string, string> Css { get; } = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string[]> _activeLinks = new(StringComparer.Ordinal);
        public string[] ActiveLinks => _activeLinks.Values.SelectMany(urls => urls).ToArray();
        public int[] FailedIndexes { get; set; } = [];
        public int ClearCalls { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, params object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken,
            params object?[]? args)
        {
            object? result = null;
            switch (identifier)
            {
                case "import":
                    result = this;
                    break;
                case "createUrl":
                    var reference = Assert.IsType<DotNetStreamReference>(args![0]);
                    using (var bytes = new MemoryStream())
                    {
                        await reference.Stream.CopyToAsync(bytes, cancellationToken);
                        var url = $"blob:theme-{++_urlCount}";
                        Css[url] = Encoding.UTF8.GetString(bytes.ToArray());
                        result = url;
                    }
                    break;
                case "revokeUrl":
                    Revoked.Add(Assert.IsType<string>(args![0]));
                    break;
                case "createStylesheet":
                    var generated = $"blob:generated-{++_urlCount}";
                    Css[generated] = Assert.IsType<string>(args![0]);
                    result = generated;
                    break;
                case "revokeStylesheets":
                    Revoked.AddRange(Assert.IsType<string[]>(args![0]));
                    break;
                case "replace":
                    var ownerId = Assert.IsType<string>(args![0]);
                    var urls = Assert.IsType<string[]>(args[1]);
                    Replacements.Add(urls);
                    _activeLinks[ownerId] = urls.Where((_, index) => !FailedIndexes.Contains(index)).ToArray();
                    result = FailedIndexes;
                    break;
                case "clear":
                    _activeLinks.Remove(Assert.IsType<string>(args![0]));
                    ++ClearCalls;
                    break;
                default:
                    throw new InvalidOperationException(identifier);
            }

            return result is TValue value ? value : default!;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Declared_order_is_preserved_and_failed_candidates_keep_the_active_theme_until_replacement()
    {
        var browser = new Browser();
        var diagnostics = new PlayerDiagnostics();
        await using var owner = new StoryStylesheetOwner(browser);
        await using var first = CreateStory(
            [("first.css", "first"), ("last.css", "last")],
            out var firstCompilation);

        await owner.ApplyAsync(firstCompilation, first, diagnostics);
        var firstUrls = Assert.Single(browser.Replacements);
        Assert.Equal(["first", "last"], firstUrls.Select(url => browser.Css[url]));

        var failedCompilation = StoryCompiler.Compile(new StorySource(
            new Dictionary<string, string>
            {
                [StorySource.ManifestFileName] = "game: [",
                ["main.tale"] = "=== start\nInvalid candidate.",
            },
            stylesheetPaths: ["failed.css"]));
        Assert.False(failedCompilation.Success);
        await owner.ApplyAsync(failedCompilation, null, diagnostics);
        Assert.Single(browser.Replacements);
        Assert.Equal(firstUrls, browser.ActiveLinks);
        Assert.Empty(browser.Revoked);

        await using var second = CreateStory([("second.css", "second")], out var secondCompilation);
        await owner.ApplyAsync(secondCompilation, second, diagnostics);
        Assert.Equal(["second"], browser.Replacements[1].Select(url => browser.Css[url]));
        Assert.Equal(browser.Replacements[1], browser.ActiveLinks);
        Assert.Equal(firstUrls, browser.Revoked);
    }

    [Fact]
    public async Task Stylesheet_load_errors_are_reported_and_failed_urls_are_released()
    {
        var browser = new Browser { FailedIndexes = [0] };
        var diagnostics = new PlayerDiagnostics();
        await using var owner = new StoryStylesheetOwner(browser);
        await using var loaded = CreateStory([("broken.css", "broken"), ("good.css", "good")], out var compilation);

        await owner.ApplyAsync(compilation, loaded, diagnostics);

        Assert.Contains("Load story stylesheet: storage or network failure", diagnostics.CreateReport());
        Assert.Equal(["blob:theme-2"], browser.ActiveLinks);
        Assert.Contains("blob:theme-1", browser.Revoked);
    }

    [Fact]
    public async Task Clearing_and_disposal_remove_links_and_revoke_their_urls()
    {
        var browser = new Browser();
        var diagnostics = new PlayerDiagnostics();
        var owner = new StoryStylesheetOwner(browser);
        await using var loaded = CreateStory([("theme.css", "theme")], out var compilation);
        await owner.ApplyAsync(compilation, loaded, diagnostics);

        await owner.ClearAsync(diagnostics);

        Assert.Empty(browser.ActiveLinks);
        Assert.Contains("blob:theme-1", browser.Revoked);
        await owner.DisposeAsync();
        Assert.Equal(1, browser.ClearCalls);
    }

    [Fact]
    public async Task Clearing_one_owner_preserves_the_other_owners_stylesheets()
    {
        var browser = new Browser();
        var diagnostics = new PlayerDiagnostics();
        await using var firstOwner = new StoryStylesheetOwner(browser);
        await using var secondOwner = new StoryStylesheetOwner(browser);
        await using var first = CreateStory([("first.css", "first")], out var firstCompilation);
        await using var second = CreateStory([("second.css", "second")], out var secondCompilation);

        await firstOwner.ApplyAsync(firstCompilation, first, diagnostics);
        var firstUrls = browser.ActiveLinks;
        await secondOwner.ApplyAsync(secondCompilation, second, diagnostics);
        var secondUrls = browser.ActiveLinks.Except(firstUrls).ToArray();
        Assert.Equal(2, browser.ActiveLinks.Length);

        await firstOwner.ClearAsync(diagnostics);

        Assert.Equal(secondUrls, browser.ActiveLinks);
        Assert.DoesNotContain(firstUrls[0], browser.ActiveLinks);
    }

    private static StoryAssets CreateStory((string Path, string Css)[] stylesheets, out CompilationResult compilation)
        => CreateStory(stylesheets.ToDictionary(sheet => sheet.Path, sheet => sheet.Css),
            stylesheets.Select(sheet => sheet.Path), [], out compilation);

    private static StoryAssets CreateStory(IReadOnlyDictionary<string, string> files,
        IEnumerable<string> stylesheets, IEnumerable<string> images, out CompilationResult compilation)
    {
        var declarations = string.Join('\n', stylesheets.Select(path => $"    - {path}"));
        var manifest = TestStories.DefaultYaml + "\ntheme:\n  stylesheets:\n" + declarations + "\n";
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest,
            ["main.tale"] = "=== start\nTheme test.\n-> END",
        }, imagePaths: images, stylesheetPaths: files.Keys.Where(path => path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)));
        compilation = StoryCompiler.Compile(source);
        Assert.True(compilation.Success, string.Join("\n", compilation.Diagnostics));
        return StoryAssets.FromSource(source, new AssetSource(files));
    }
}
