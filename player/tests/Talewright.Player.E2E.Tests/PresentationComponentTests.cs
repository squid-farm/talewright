using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Talewright.Player.Components;
using Talewright.Player.Library;
using Talewright.Runtime;
using Talewright.Runtime.Saves;
using Talewright.Testing;

namespace Talewright.Player.E2E.Tests;

public sealed class PresentationComponentTests
{
    [Fact]
    public async Task Custom_layout_composes_the_library_and_independent_resume_prompts()
    {
        var html = await RenderAsync<CustomLayout>();

        Assert.Contains("Story library", html);
        Assert.Contains("Open a story file", html);
        Assert.Contains("Resume saved game", html);
        Assert.Equal(2, Regex.Matches(html, "id=\"tw-resume-heading-[a-f0-9]+\"").Count);
        Assert.Equal(2, Regex.Matches(html, "aria-labelledby=\"tw-resume-heading-[a-f0-9]+\"").Count);
        Assert.DoesNotContain("id=\"tw-resume-heading\"", html);
    }

    [Fact]
    public async Task Custom_layout_controls_invoke_their_host_actions()
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IJSRuntime, UnusedJsRuntime>()
            .BuildServiceProvider();
        await using var renderer = new InteractionRenderer(services, services.GetRequiredService<ILoggerFactory>());

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var layout = new CustomLayout();
            var (library, firstPrompt, secondPrompt) = await renderer.MountAsync(layout);

            // Blazor populates the capture frame's ID on the initial render.
            var diagnosticsButtonId = await renderer.ClickAsync(library, "Diagnostics");
            Assert.False(string.IsNullOrEmpty(diagnosticsButtonId));
            Assert.Equal(diagnosticsButtonId, layout.DiagnosticsReturnFocus.Id);

            await renderer.ClickAsync(library, CustomLayout.Story.Title);
            Assert.Same(CustomLayout.Story, layout.OpenedStory);
            await renderer.ClickAsync(library, "Back to The Observatory");

            await renderer.ClickAsync(firstPrompt, "Resume saved game");
            await renderer.ClickAsync(secondPrompt, "Start a new game");
            Assert.Equal(new[] { "back to story", "resume first", "new second" }, layout.Actions);
        });
    }

    [Fact]
    public async Task Library_view_renders_empty_state_return_action_upload_and_errors()
    {
        var html = await RenderAsync<StoryLibraryView>(new Dictionary<string, object?>
        {
            [nameof(StoryLibraryView.Entries)] = Array.Empty<StoryEntry>(),
            [nameof(StoryLibraryView.CurrentStoryTitle)] = "The Old Gate",
            [nameof(StoryLibraryView.Error)] = "Couldn't open the story.",
            [nameof(StoryLibraryView.FailedTitle)] = "Broken story",
            [nameof(StoryLibraryView.Diagnostics)] = new[]
            {
                new Talewright.Talemark.Diagnostics.Diagnostic(
                    Talewright.Talemark.Diagnostics.DiagnosticSeverity.Error, "TEST", "Invalid story.",
                    Talewright.Talemark.Diagnostics.SourceLocation.None),
            },
            [nameof(StoryLibraryView.OnOpen)] = EventCallback.Factory.Create<StoryEntry>(this, _ => Task.CompletedTask),
            [nameof(StoryLibraryView.OnUpload)] = EventCallback.Factory.Create<InputFileChangeEventArgs>(this, _ => Task.CompletedTask),
            [nameof(StoryLibraryView.OnResumeStory)] = EventCallback.Factory.Create(this, () => Task.CompletedTask),
            [nameof(StoryLibraryView.OnOpenDiagnostics)] = EventCallback.Factory.Create<ElementReference>(this, _ => Task.CompletedTask),
        });

        Assert.Contains("No stories found.", html);
        Assert.Contains("Back to The Old Gate", html);
        Assert.Contains("Open a story file", html);
        Assert.Contains("aria-label=\"Story archive\"", html);
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("Broken story has problems", html);
    }

    [Fact]
    public async Task Autosave_prompt_renders_summary_and_retry_contracts()
    {
        var available = await RenderAsync<AutosaveResumePrompt>(new Dictionary<string, object?>
        {
            [nameof(AutosaveResumePrompt.State)] = AutosaveResumeState.Available,
            [nameof(AutosaveResumePrompt.Summary)] = new SaveSummary(
                "The Old Gate", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "Ada"),
            [nameof(AutosaveResumePrompt.OnResume)] = EventCallback.Factory.Create(this, () => Task.CompletedTask),
            [nameof(AutosaveResumePrompt.OnStartNewGame)] = EventCallback.Factory.Create(this, () => Task.CompletedTask),
            [nameof(AutosaveResumePrompt.OnRetryCheck)] = EventCallback.Factory.Create(this, () => Task.CompletedTask),
        });
        var unavailable = await RenderAsync<AutosaveResumePrompt>(new Dictionary<string, object?>
        {
            [nameof(AutosaveResumePrompt.State)] = AutosaveResumeState.Unavailable,
            [nameof(AutosaveResumePrompt.Error)] = "Couldn't read this story's autosave.",
            [nameof(AutosaveResumePrompt.CanRetryCheck)] = true,
            [nameof(AutosaveResumePrompt.OnResume)] = EventCallback.Factory.Create(this, () => Task.CompletedTask),
            [nameof(AutosaveResumePrompt.OnStartNewGame)] = EventCallback.Factory.Create(this, () => Task.CompletedTask),
            [nameof(AutosaveResumePrompt.OnRetryCheck)] = EventCallback.Factory.Create(this, () => Task.CompletedTask),
        });

        Assert.Contains("The Old Gate", available);
        Assert.Contains("Ada", available);
        Assert.Contains("Resume saved game", available);
        Assert.Contains("Start a new game", available);
        Assert.Contains("role=\"alert\"", unavailable);
        Assert.Contains("Retry autosave check", unavailable);
        Assert.Contains("Start a new game", unavailable);
    }

    [Fact]
    public async Task Library_startup_status_renders_retry_and_diagnostics_actions()
    {
        var html = await RenderAsync<LibraryStartupStatus>(new Dictionary<string, object?>
        {
            [nameof(LibraryStartupStatus.State)] = LibraryStartupState.Failed,
            [nameof(LibraryStartupStatus.Title)] = "Broken story",
            [nameof(LibraryStartupStatus.Error)] = "Couldn't open the story.",
            [nameof(LibraryStartupStatus.CanRetry)] = true,
            [nameof(LibraryStartupStatus.OnRetry)] = EventCallback.Factory.Create(this, () => Task.CompletedTask),
            [nameof(LibraryStartupStatus.OnOpenDiagnostics)] = EventCallback.Factory.Create<ElementReference>(this, _ => Task.CompletedTask),
        });

        Assert.Contains("aria-label=\"Story startup\"", html);
        Assert.Contains("Retry opening story", html);
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("Diagnostics", html);
    }

    [Fact]
    public async Task Direct_story_player_uses_the_reusable_autosave_check_prompt()
    {
        var html = await RenderAsync<StoryPlayer>(new Dictionary<string, object?>
        {
            [nameof(StoryPlayer.Story)] = TestStories.Linear.Compile(),
            [nameof(StoryPlayer.SaveStore)] = new EmptySaveStore(),
        });

        Assert.Contains("aria-label=\"Checking saved progress\"", html);
        Assert.Contains("Checking for an autosave…", html);
        Assert.DoesNotContain("class=\"tw-transcript\"", html);
    }

    private static async Task<string> RenderAsync<TComponent>(IDictionary<string, object?>? parameters = null)
        where TComponent : IComponent
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IJSRuntime, UnusedJsRuntime>()
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var view = parameters is null
                ? await renderer.RenderComponentAsync<TComponent>(ParameterView.Empty)
                : await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters));
            return view.ToHtmlString();
        });
    }

    private sealed class CustomLayout : ComponentBase
    {
        public static readonly StoryEntry Story = new("gate", "The Old Gate", "Test library");
        public StoryEntry? OpenedStory { get; private set; }
        public ElementReference DiagnosticsReturnFocus { get; private set; }
        public List<string> Actions { get; } = [];

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "main");
            builder.AddAttribute(1, "aria-label", "Story library");
            builder.OpenComponent<StoryLibraryView>(2);
            builder.AddAttribute(3, nameof(StoryLibraryView.Entries), new[] { new StoryEntry("observatory", "The Observatory", "Test library"), Story });
            builder.AddAttribute(4, nameof(StoryLibraryView.OnOpen), EventCallback.Factory.Create<StoryEntry>(this, entry => { OpenedStory = entry; }));
            builder.AddAttribute(5, nameof(StoryLibraryView.OnUpload), EventCallback.Factory.Create<InputFileChangeEventArgs>(this, _ => Task.CompletedTask));
            builder.AddAttribute(6, nameof(StoryLibraryView.OnResumeStory), EventCallback.Factory.Create(this, () => Actions.Add("back to story")));
            builder.AddAttribute(7, nameof(StoryLibraryView.OnOpenDiagnostics), EventCallback.Factory.Create<ElementReference>(this, button => { DiagnosticsReturnFocus = button; }));
            builder.AddAttribute(8, nameof(StoryLibraryView.CurrentStoryTitle), "The Observatory");
            builder.CloseComponent();
            builder.OpenComponent<AutosaveResumePrompt>(9);
            builder.AddAttribute(10, nameof(AutosaveResumePrompt.State), AutosaveResumeState.Available);
            builder.AddAttribute(11, nameof(AutosaveResumePrompt.OnResume), EventCallback.Factory.Create(this, () => Actions.Add("resume first")));
            builder.AddAttribute(12, nameof(AutosaveResumePrompt.OnStartNewGame), EventCallback.Factory.Create(this, () => Actions.Add("new first")));
            builder.AddAttribute(13, nameof(AutosaveResumePrompt.OnRetryCheck), EventCallback.Factory.Create(this, () => Actions.Add("retry first")));
            builder.CloseComponent();
            builder.OpenComponent<AutosaveResumePrompt>(14);
            builder.AddAttribute(15, nameof(AutosaveResumePrompt.State), AutosaveResumeState.Available);
            builder.AddAttribute(16, nameof(AutosaveResumePrompt.OnResume), EventCallback.Factory.Create(this, () => Actions.Add("resume second")));
            builder.AddAttribute(17, nameof(AutosaveResumePrompt.OnStartNewGame), EventCallback.Factory.Create(this, () => Actions.Add("new second")));
            builder.AddAttribute(18, nameof(AutosaveResumePrompt.OnRetryCheck), EventCallback.Factory.Create(this, () => Actions.Add("retry second")));
            builder.CloseComponent();
            builder.CloseElement();
        }
    }

#pragma warning disable BL0006
    private sealed class InteractionRenderer(IServiceProvider services, ILoggerFactory loggerFactory) : Renderer(services, loggerFactory)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public async Task<(int Library, int FirstPrompt, int SecondPrompt)> MountAsync(CustomLayout layout)
        {
            var rootId = AssignRootComponentId(layout);
            await RenderRootComponentAsync(rootId, ParameterView.Empty);
            var children = Frames(rootId).Where(frame => frame.FrameType == RenderTreeFrameType.Component).ToArray();
            var library = Assert.Single(children, frame => frame.ComponentType == typeof(StoryLibraryView));
            var prompts = children.Where(frame => frame.ComponentType == typeof(AutosaveResumePrompt)).ToArray();
            Assert.Equal(2, prompts.Length);
            return (library.ComponentId, prompts[0].ComponentId, prompts[1].ComponentId);
        }

        public async Task<string?> ClickAsync(int componentId, string label)
        {
            var frames = Frames(componentId).ToArray();
            var matches = new List<RenderTreeFrame[]>();
            for (var i = 0; i < frames.Length; i++)
            {
                var frame = frames[i];
                if (frame.FrameType != RenderTreeFrameType.Element || frame.ElementName != "button")
                    continue;

                var contents = frames[(i + 1)..(i + frame.ElementSubtreeLength)];
                var text = string.Concat(contents.Where(child => child.FrameType == RenderTreeFrameType.Text)
                    .Select(child => child.TextContent));
                if (text.StartsWith(label, StringComparison.Ordinal))
                    matches.Add(contents);
            }

            var button = Assert.Single(matches);
            var click = Assert.Single(button, frame => frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == "onclick");
            Assert.NotEqual(0UL, click.AttributeEventHandlerId);
            var referenceId = button.SingleOrDefault(frame => frame.FrameType == RenderTreeFrameType.ElementReferenceCapture)
                .ElementReferenceCaptureId;
            await DispatchEventAsync(click.AttributeEventHandlerId, null, new MouseEventArgs());
            return referenceId;
        }

        private IEnumerable<RenderTreeFrame> Frames(int componentId)
        {
            var frames = GetCurrentRenderTreeFrames(componentId);
            return frames.Array.Take(frames.Count);
        }

        // No browser DOM is mounted, so skip DOM-dependent OnAfterRender callbacks such as InputFile initialization.
        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.FromCanceled(new CancellationToken(canceled: true));
        protected override void HandleException(Exception exception) => throw exception;
    }
#pragma warning restore BL0006

    private sealed class UnusedJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new InvalidOperationException("Static rendering must not invoke JavaScript.");

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new InvalidOperationException("Static rendering must not invoke JavaScript.");
    }

    private sealed class EmptySaveStore : ISaveStore
    {
        public Task<IReadOnlyList<string>> ListAsync(string storyId) => throw new NotSupportedException();
        public Task<byte[]> ReadAsync(string storyId, string slot) => throw new NotSupportedException();
        public Task WriteAsync(string storyId, string slot, byte[] data, bool overwrite = false) => throw new NotSupportedException();
        public Task<byte[]> ReadQuickAsync(string storyId) => throw new NotSupportedException();
        public Task WriteQuickAsync(string storyId, byte[] data) => throw new NotSupportedException();
        public Task<byte[]> ReadAutosaveAsync(string storyId) => throw new NotSupportedException();
        public Task WriteAutosaveAsync(string storyId, byte[] data) => throw new NotSupportedException();
        public Task<TriggerSave> ReadTriggerAsync(string storyId) => throw new NotSupportedException();
        public Task WriteTriggerAsync(string storyId, TriggerSave save) => throw new NotSupportedException();
    }
}
