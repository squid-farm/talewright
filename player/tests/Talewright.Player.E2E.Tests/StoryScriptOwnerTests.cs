using System.Text;
using System.Text.Json;
using Microsoft.JSInterop;
using Talewright.Player.Diagnostics;
using Talewright.Player.Library;
using Talewright.Talemark.Compilation;
using Talewright.Testing;

namespace Talewright.Player.E2E.Tests;

public sealed class StoryScriptOwnerTests
{
    private sealed class AssetSource(IReadOnlyDictionary<string, string> assets) : IStoryAssetSource
    {
        public ValueTask<Stream> OpenAsync(string path, CancellationToken cancellationToken) =>
            assets.TryGetValue(path, out var text)
                ? ValueTask.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(text)))
                : ValueTask.FromException<Stream>(new IOException($"Missing {path}."));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Browser : IJSRuntime, IJSObjectReference
    {
        private int _urlCount;
        public Dictionary<string, string> Text { get; } = new(StringComparer.Ordinal);
        public List<(string Path, string Url)[]> Mounts { get; } = [];
        public List<string> Revoked { get; } = [];
        public List<string> Calls { get; } = [];
        public object? Reporter { get; private set; }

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
                        var url = $"blob:script-{++_urlCount}";
                        Text[url] = Encoding.UTF8.GetString(bytes.ToArray());
                        result = url;
                    }
                    break;
                case "revokeUrl":
                    Revoked.Add(Assert.IsType<string>(args![0]));
                    break;
                case "mount":
                    Calls.Add(identifier);
                    using (var json = JsonDocument.Parse(JsonSerializer.Serialize(args![1])))
                    {
                        Mounts.Add(json.RootElement.EnumerateArray()
                            .Select(script => (script.GetProperty("Path").GetString()!, script.GetProperty("Url").GetString()!))
                            .ToArray());
                    }
                    Reporter = args[2];
                    break;
                case "unmount":
                    Calls.Add(identifier);
                    break;
                default:
                    throw new InvalidOperationException(identifier);
            }

            return result is TValue value ? value : default!;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Scripts_mount_in_declared_order_and_unmount_revokes_their_urls()
    {
        var browser = new Browser();
        await using var assets = CreateStory(new Dictionary<string, string>
        {
            ["scripts/z.js"] = "z", ["scripts/a.js"] = "a",
        }, ["scripts/z.js", "scripts/a.js"]);
        await using var owner = new StoryScriptOwner(browser, new PlayerDiagnostics());

        await owner.MountAsync(assets, ["scripts/z.js", "scripts/a.js"]);

        var mounted = Assert.Single(browser.Mounts);
        Assert.Equal(["scripts/z.js", "scripts/a.js"], mounted.Select(script => script.Path));
        Assert.Equal(["z", "a"], mounted.Select(script => browser.Text[script.Url]));
        Assert.Empty(browser.Revoked);

        await owner.UnmountAsync();

        Assert.Equal(["mount", "unmount"], browser.Calls);
        Assert.Equal(mounted.Select(script => script.Url).Order(), browser.Revoked.Order());
        Assert.False(owner.IsMounted);
    }

    [Fact]
    public async Task Remounting_creates_fresh_module_urls()
    {
        var browser = new Browser();
        await using var assets = CreateStory(new Dictionary<string, string> { ["hook.js"] = "hook" }, ["hook.js"]);
        await using var owner = new StoryScriptOwner(browser, new PlayerDiagnostics());

        await owner.MountAsync(assets, ["hook.js"]);
        await owner.UnmountAsync();
        await owner.MountAsync(assets, ["hook.js"]);

        Assert.NotEqual(browser.Mounts[0][0].Url, browser.Mounts[1][0].Url);
    }

    [Fact]
    public async Task Unreadable_scripts_are_reported_without_blocking_the_others()
    {
        var browser = new Browser();
        var diagnostics = new PlayerDiagnostics();
        await using var assets = CreateStory(new Dictionary<string, string> { ["good.js"] = "good" },
            ["missing.js", "good.js"]);
        await using var owner = new StoryScriptOwner(browser, diagnostics);

        await owner.MountAsync(assets, ["missing.js", "good.js"]);

        Assert.Equal(["good.js"], Assert.Single(browser.Mounts).Select(script => script.Path));
        Assert.Contains("Run story script: module failed to load", diagnostics.CreateReport());
    }

    [Theory]
    [InlineData("import", "module failed to load")]
    [InlineData("missing-mount", "module has no mount export")]
    [InlineData("mount", "mount failed")]
    [InlineData("dispose", "dispose failed")]
    [InlineData("listener", "subscriber failed")]
    public void Browser_script_failures_are_recorded_as_player_diagnostics(string cause, string description)
    {
        var diagnostics = new PlayerDiagnostics();
        var owner = new StoryScriptOwner(new Browser(), diagnostics);

        owner.ReportFailure(cause);

        Assert.Contains($"Run story script: {description}", diagnostics.CreateReport());
    }

    private static StoryAssets CreateStory(IReadOnlyDictionary<string, string> files, string[] scripts)
    {
        var source = new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = TestStories.DefaultYaml + "\nscripts:\n"
                + string.Join('\n', scripts.Select(path => $"  - {path}")) + "\n",
            ["main.tale"] = "=== start\nScript test.\n-> END",
        }, scriptPaths: scripts);
        var compilation = StoryCompiler.Compile(source);
        Assert.True(compilation.Success, string.Join("\n", compilation.Diagnostics));
        return StoryAssets.FromSource(source, new AssetSource(files));
    }
}
