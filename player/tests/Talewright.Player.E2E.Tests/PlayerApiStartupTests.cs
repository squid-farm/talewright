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

#pragma warning disable BL0006
    private sealed class PlayerRenderer(IServiceProvider services, ILoggerFactory loggerFactory) : Renderer(services, loggerFactory)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        public TaskCompletionSource PromptRendered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _rootId;

        public Task MountAsync(StoryDefinition story, ISaveStore saves)
        {
            _rootId = AssignRootComponentId(InstantiateComponent(typeof(StoryPlayer)));
            return RenderRootComponentAsync(_rootId, ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(StoryPlayer.Story)] = story,
                [nameof(StoryPlayer.SaveStore)] = saves,
            }));
        }

        public Task ClickAsync(string label)
        {
            var handler = FindButtonHandler(label);
            Assert.True(handler != 0, $"No click handler found for '{label}'.");
            return DispatchEventAsync(handler, null, new MouseEventArgs());
        }

        private ulong FindButtonHandler(string label)
        {
            var frames = GetCurrentRenderTreeFrames(_rootId);
            var handler = 0UL;
            foreach (var frame in frames.Array.AsSpan(0, frames.Count))
            {
                if (frame.FrameType == RenderTreeFrameType.Element) handler = 0;
                if (frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == "onclick")
                    handler = frame.AttributeEventHandlerId;
                if (frame.FrameType == RenderTreeFrameType.Text && frame.TextContent == label) return handler;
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
        public List<(string Type, PlayerApiSnapshot Snapshot)> Transitions { get; } = [];
        public TaskCompletionSource Installed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, params object?[]? args)
        {
            if (identifier == "import" && this is TValue module) return ValueTask.FromResult(module);
            if (identifier is "install" or "publish")
            {
                Transitions.Add((Assert.IsType<string>(args![1]), Assert.IsType<PlayerApiSnapshot>(args[0])));
                if (identifier == "install") Installed.TrySetResult();
            }
            return ValueTask.FromResult(default(TValue)!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, params object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
