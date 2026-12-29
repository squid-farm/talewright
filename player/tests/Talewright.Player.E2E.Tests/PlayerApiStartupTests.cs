using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Talewright.Player.Api;
using Talewright.Player.Components;
using Talewright.Player.Preferences;
using Talewright.Runtime;
using Talewright.Runtime.Saves;
using Talewright.Talemark.Model;
using Talewright.Testing;

namespace Talewright.Player.E2E.Tests;

public sealed class PlayerApiStartupTests
{
    [Theory]
    [InlineData("Resume saved game", "load", "second")]
    [InlineData("Start a new game", "start", "start")]
    [InlineData(null, "start", "start")]
    public async Task Standalone_player_publishes_only_the_committed_startup_snapshot(
        string? autosaveChoice, string eventType, string scene)
    {
        var directory = Directory.CreateTempSubdirectory("talewright-api-startup-");
        try
        {
            var story = TestStories.Linear.Compile();
            var saves = new FileSaveStore(directory.FullName);
            if (autosaveChoice is not null)
            {
                var history = new StoryHistory(story, seed: 42);
                history.Choose("c0");
                await saves.WriteAutosaveAsync(story.Id, history.Save());
            }

            var bridge = new BrowserApi();
            await using var services = new ServiceCollection().AddLogging()
                .AddSingleton<IJSRuntime>(bridge).AddSingleton<PlayerPreferencesStore>().BuildServiceProvider();
            await using var renderer = new PlayerRenderer(services, services.GetRequiredService<ILoggerFactory>());
            await renderer.Dispatcher.InvokeAsync(() => renderer.MountAsync(story, saves));
            if (autosaveChoice is not null)
            {
                await renderer.PromptRendered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await renderer.Dispatcher.InvokeAsync(async () =>
                {
                    Assert.Empty(bridge.Transitions);
                    await renderer.ClickAsync(autosaveChoice);
                });
            }
            await bridge.Installed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await renderer.Dispatcher.InvokeAsync(() =>
            {
                var transition = Assert.Single(bridge.Transitions);
                Assert.Equal(eventType, transition.Type);
                Assert.Equal(scene, transition.Snapshot.Meta.CurrentScene);
                Assert.Equal(scene, transition.Snapshot.Frame?.Scene);
                Assert.Equal(1, transition.Snapshot.Meta.Revision);
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("import")]
    [InlineData("install")]
    public async Task Disposing_the_player_while_the_api_is_starting_leaves_window_talewright_absent(string heldCall)
    {
        var directory = Directory.CreateTempSubdirectory("talewright-api-dispose-");
        try
        {
            var bridge = new BrowserApi { HeldCall = heldCall };
            await using var services = new ServiceCollection().AddLogging()
                .AddSingleton<IJSRuntime>(bridge).AddSingleton<PlayerPreferencesStore>().BuildServiceProvider();
            var renderer = new PlayerRenderer(services, services.GetRequiredService<ILoggerFactory>());
            await renderer.Dispatcher.InvokeAsync(() =>
                renderer.MountAsync(TestStories.Linear.Compile(), new FileSaveStore(directory.FullName)));
            await bridge.HeldCallStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Disposal can wait on interop queued behind the held call, so release it before awaiting disposal.
            var disposing = ((IAsyncDisposable)renderer).DisposeAsync().AsTask();
            await renderer.Dispatcher.InvokeAsync(() => { });
            bridge.ReleaseHeldCall.SetResult();
            await disposing.WaitAsync(TimeSpan.FromSeconds(5));
            var settled = await Task.WhenAny(bridge.ApiModuleDisposed.Task, Task.Delay(TimeSpan.FromSeconds(5)));

            await renderer.Dispatcher.InvokeAsync(() =>
            {
                var calls = string.Join(" | ", bridge.Calls);
                Assert.True(settled == bridge.ApiModuleDisposed.Task, $"The API module was never disposed; interop calls: {calls}");
                Assert.False(bridge.WindowTalewrightInstalled, $"window.Talewright remained installed; interop calls: {calls}");
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Replacing_story_uninstalls_old_api_during_autosave_check_and_starts_fresh_game()
    {
        await using var services = new ServiceCollection().AddLogging()
            .AddSingleton<IJSRuntime>(new BrowserApi()).AddSingleton<PlayerPreferencesStore>().BuildServiceProvider();
        var bridge = (BrowserApi)services.GetRequiredService<IJSRuntime>();
        await using var renderer = new PlayerRenderer(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(() => renderer.MountAsync(TestStories.Linear.Compile()));
        await bridge.Installed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var saves = new BlockingAutosaveStore();
        var replacementStory = new StoryFixture(
            "gates", TestStories.DefaultManifest(id: "gates").Build(), TestStories.Gates.Tale).Compile();
        var replacement = renderer.Dispatcher.InvokeAsync(() =>
            renderer.UpdateAsync(replacementStory, saves));
        await saves.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await bridge.Uninstalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await renderer.Dispatcher.InvokeAsync(() =>
        {
            Assert.False(bridge.WindowTalewrightInstalled);
            Assert.Single(bridge.Transitions);
        });

        saves.ReleaseRead.SetResult();
        await replacement.WaitAsync(TimeSpan.FromSeconds(5));
        await bridge.TwoTransitionsPublished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await renderer.Dispatcher.InvokeAsync(() =>
        {
            var transition = bridge.Transitions[1];
            Assert.Equal("start", transition.Type);
            Assert.Equal("gates", transition.Snapshot.Meta.StoryId);
        });
    }

#pragma warning disable BL0006
    private sealed class PlayerRenderer(IServiceProvider services, ILoggerFactory loggerFactory) : Renderer(services, loggerFactory)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        public TaskCompletionSource PromptRendered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _rootId;

        public Task MountAsync(StoryDefinition story, ISaveStore? saves = null)
        {
            _rootId = AssignRootComponentId(InstantiateComponent(typeof(StoryPlayer)));
            return RenderRootComponentAsync(_rootId, Parameters(story, saves));
        }

        public Task UpdateAsync(StoryDefinition story, ISaveStore? saves) =>
            RenderRootComponentAsync(_rootId, Parameters(story, saves));

        private static ParameterView Parameters(StoryDefinition story, ISaveStore? saves) =>
            ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(StoryPlayer.Story)] = story,
                [nameof(StoryPlayer.SaveStore)] = saves,
            });

        public Task ClickAsync(string label)
        {
            var handler = FindButtonHandler(label);
            Assert.True(handler != 0, $"No click handler found for '{label}'.");
            return DispatchEventAsync(handler, null, new MouseEventArgs());
        }

        private ulong FindButtonHandler(string label) => FindButtonHandler(_rootId, label);

        private ulong FindButtonHandler(int componentId, string label)
        {
            var frames = GetCurrentRenderTreeFrames(componentId);
            var handler = 0UL;
            List<int>? childComponents = null;
            foreach (var frame in frames.Array.AsSpan(0, frames.Count))
            {
                if (frame.FrameType == RenderTreeFrameType.Element) handler = 0;
                if (frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == "onclick")
                    handler = frame.AttributeEventHandlerId;
                if (frame.FrameType == RenderTreeFrameType.Text && frame.TextContent == label) return handler;
                if (frame.FrameType == RenderTreeFrameType.Component)
                    (childComponents ??= []).Add(frame.ComponentId);
            }
            if (childComponents is not null)
            {
                foreach (var childComponent in childComponents)
                {
                    handler = FindButtonHandler(childComponent, label);
                    if (handler != 0) return handler;
                }
            }
            return 0;
        }

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
        {
            if (FindButtonHandler("Resume saved game") != 0) PromptRendered.TrySetResult();
            return Task.CompletedTask;
        }

        protected override void HandleException(Exception exception) => throw exception;
    }
#pragma warning restore BL0006

    private sealed class BrowserApi : IJSRuntime, IJSObjectReference
    {
        private const string ApiModulePath = "./_content/Talewright.Player/TalewrightApi.js";
        private readonly ApiModule _api;
        private Task _pending = Task.CompletedTask;

        public BrowserApi() => _api = new ApiModule(this);

        public List<(string Type, PlayerApiSnapshot Snapshot)> Transitions { get; } = [];
        public TaskCompletionSource Installed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Uninstalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource TwoTransitionsPublished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? HeldCall { get; init; }
        public TaskCompletionSource HeldCallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseHeldCall { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ApiModuleDisposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Calls { get; } = [];
        public bool WindowTalewrightInstalled { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, params object?[]? args)
        {
            if (identifier == "import" && Equals(args?[0], ApiModulePath))
                return Enqueue("import-api", HeldCall == "import", () => (TValue)(object)_api);
            return Enqueue(identifier, held: false, () => identifier == "import" && this is TValue module ? module : default!);
        }

        // Mirrors TalewrightApi.js: one installation per page, and uninstall is a no-op when absent.
        private ValueTask<TValue> InvokeApi<TValue>(string identifier, object?[]? args) =>
            Enqueue(identifier, identifier == "install" && HeldCall == "install", () =>
            {
                if (identifier is "install" or "publish")
                {
                    Transitions.Add((Assert.IsType<string>(args![1]), Assert.IsType<PlayerApiSnapshot>(args[0])));
                    if (Transitions.Count == 2) TwoTransitionsPublished.TrySetResult();
                    if (identifier == "install")
                    {
                        if (WindowTalewrightInstalled) throw new JSException("window.Talewright is already installed.");
                        WindowTalewrightInstalled = true;
                        Installed.TrySetResult();
                    }
                }
                if (identifier == "uninstall")
                {
                    WindowTalewrightInstalled = false;
                    Uninstalled.TrySetResult();
                }
                return default(TValue)!;
            });

        // Like the browser, interop calls run in the order they were issued, so a held call delays later ones.
        private ValueTask<TValue> Enqueue<TValue>(string call, bool held, Func<TValue> run)
        {
            if (!held && _pending.IsCompleted)
            {
                Calls.Add(call);
                return ValueTask.FromResult(run());
            }
            var result = RunAfterAsync(_pending, call, held, run);
            _pending = result;
            return new ValueTask<TValue>(result);
        }

        private async Task<TValue> RunAfterAsync<TValue>(Task previous, string call, bool held, Func<TValue> run)
        {
            await previous.ContinueWith(_ => { }, TaskScheduler.Default);
            if (held)
            {
                HeldCallStarted.TrySetResult();
                await ReleaseHeldCall.Task;
            }
            Calls.Add(call);
            return run();
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, params object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class ApiModule(BrowserApi browser) : IJSObjectReference
        {
            public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
                browser.InvokeApi<TValue>(identifier, args);

            public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
                browser.InvokeApi<TValue>(identifier, args);

            public async ValueTask DisposeAsync()
            {
                await browser.Enqueue("dispose-api", held: false, () => true);
                browser.ApiModuleDisposed.TrySetResult();
            }
        }
    }

    private sealed class BlockingAutosaveStore : ISaveStore
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<string>> ListAsync(string storyId) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<byte[]> ReadAsync(string storyId, string slot) => throw new NotSupportedException();
        public Task WriteAsync(string storyId, string slot, byte[] data, bool overwrite = false) => Task.CompletedTask;
        public Task<byte[]> ReadQuickAsync(string storyId) => throw new NotSupportedException();
        public Task WriteQuickAsync(string storyId, byte[] data) => Task.CompletedTask;

        public async Task<byte[]> ReadAutosaveAsync(string storyId)
        {
            ReadStarted.TrySetResult();
            await ReleaseRead.Task;
            throw new FileNotFoundException();
        }

        public Task WriteAutosaveAsync(string storyId, byte[] data) => Task.CompletedTask;
        public Task<TriggerSave> ReadTriggerAsync(string storyId) => throw new NotSupportedException();
        public Task WriteTriggerAsync(string storyId, TriggerSave save) => Task.CompletedTask;
    }
}
