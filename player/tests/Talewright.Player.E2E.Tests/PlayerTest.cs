using System.Diagnostics;
using Microsoft.Playwright;
using Talewright.Runtime;
using Talewright.Testing;
using Xunit.Abstractions;
using static Microsoft.Playwright.Assertions;

namespace Talewright.Player.E2E.Tests;

public abstract class PlayerTest(WebHostFixture host, ITestOutputHelper output) : IClassFixture<WebHostFixture>, IAsyncLifetime
{
    private readonly List<string> _errors = [];
    private readonly Dictionary<string, int> _expectedConsoleErrors = new(StringComparer.Ordinal);
    private bool _reloading;
    private int _document;
    private readonly Dictionary<IRequest, int> _requestDocuments = [];
    private readonly string _artifacts = Path.Combine(
        Environment.GetEnvironmentVariable("TALEWRIGHT_TEST_RESULTS") ?? Path.Combine(AppContext.BaseDirectory, "test-results"),
        PlayerTarget.IsDesktop ? "linux" : host.BrowserName, Guid.NewGuid().ToString("N"));
    protected IPlayerDriver Driver { get; private set; } = null!;
    protected IBrowserContext Context { get; private set; } = null!;
    protected IPage Page { get; private set; } = null!;
    protected string BaseUrl => host.BaseUrl;
    protected ILocator Latest => Page.GetByRole(AriaRole.Region, new() { Name = "Current passage" });
    protected ILocator RevealedPassage => Page.GetByRole(AriaRole.Group, new() { Name = "New story passage", Exact = true });
    protected ILocator Choices => Page.GetByRole(AriaRole.List, new() { Name = "Story choices" }).GetByRole(AriaRole.Button);
    protected ILocator Sheet => Page.GetByRole(AriaRole.Complementary, new() { Name = "Character sheet" });
    protected ILocator SaveStatus => Page.GetByRole(AriaRole.Status).And(Page.Locator(".tw-save-status"));
    protected string NativeSaveRoot => Path.Combine(_artifacts, "xdg-data", "Talewright", "saves");
    protected virtual bool AutoStartDesktop => true;
    protected virtual bool StartsInLibrary => true;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_artifacts);
        output.WriteLine($"Evidence: {_artifacts}");
        if (PlayerTarget.IsDesktop)
        {
            var dataHome = Path.Combine(_artifacts, "xdg-data");
            Directory.CreateDirectory(dataHome);
            Driver = new NativePlayerDriver(_artifacts, xdgDataHome: dataHome);
            if (AutoStartDesktop)
            {
                await Driver.StartAsync();
            }

            return;
        }

        output.WriteLine($"Browser: {host.BrowserName} {host.Browser.Version}; .NET: {Environment.Version}");
        Context = await host.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = host.BaseUrl,
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            ReducedMotion = ReducedMotion.Reduce,
        });
        Context.SetDefaultTimeout(10_000);
        await Context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true, Sources = true });
        Page = await Context.NewPageAsync();
        Page.SetDefaultNavigationTimeout(30_000);
        Driver = new BrowserPlayerDriver(Page);
        Page.PageError += (_, error) =>
        {
            if (!IsResizeObserverLoopNotice(error))
            {
                _errors.Add("Uncaught: " + error);
            }
        };
        Page.Console += (_, message) =>
        {
            output.WriteLine($"Console [{message.Type}]: {message.Text}");
            if (message.Type == "error")
            {
                var expected = _expectedConsoleErrors.FirstOrDefault(entry =>
                    entry.Value > 0 && message.Text.Contains(entry.Key, StringComparison.Ordinal));
                if (expected.Key is null)
                {
                    _errors.Add(message.Text);
                }
                else if (expected.Value == 1)
                {
                    _expectedConsoleErrors.Remove(expected.Key);
                }
                else
                {
                    _expectedConsoleErrors[expected.Key] = expected.Value - 1;
                }
            }
        };
        Page.FrameNavigated += (_, frame) =>
        {
            if (frame == Page.MainFrame)
            {
                _document++;
            }
        };
        Page.Request += (_, request) => _requestDocuments[request] = _document;
        Page.RequestFinished += (_, request) => _requestDocuments.Remove(request);
        Page.RequestFailed += (_, request) =>
        {
            var documentReplaced = _requestDocuments.Remove(request, out var issuedBy) && issuedBy < _document;
            if (!IsReloadCancellation(_reloading, request.ResourceType, request.Url, request.Failure)
                && !IsReplacedDocumentCancellation(request.IsNavigationRequest, documentReplaced, request.Failure))
            {
                _errors.Add($"Request failed: {request.Url}: {request.Failure}");
            }
        };
        Page.Response += (_, response) =>
        {
            if (response.Status >= 400)
            {
                _errors.Add($"HTTP {response.Status}: {response.Url}");
            }
        };
        await Page.GotoAsync(host.BaseUrl);
        if (StartsInLibrary)
        {
            await WaitForLibraryAsync();
        }
    }

    private async Task WaitForLibraryAsync()
    {
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Talewright", Exact = true }))
            .ToBeVisibleAsync(new() { Timeout = 30_000 });
        await Expect(Page.GetByLabel("Story archive")).ToBeVisibleAsync(new() { Timeout = 30_000 });
    }

    protected async Task Upload(StoryFixture fixture, string prefix = "", bool resumeAutosave = false)
    {
        await UploadBytes(fixture.Id + ".zip", fixture.Zip(prefix));
        await ResolveAutosavePromptAsync(resumeAutosave);
    }

    protected void ExpectConsoleErrorOnce(string message) =>
        _expectedConsoleErrors[message] = _expectedConsoleErrors.GetValueOrDefault(message) + 1;

    protected async Task UploadBytes(string name, byte[] bytes) =>
        await Driver.UploadAsync(name, bytes);

    protected async Task ResolveAutosavePromptAsync(bool resumeAutosave)
    {
        if (Driver is NativePlayerDriver native)
        {
            var timer = Stopwatch.StartNew();
            AccessibleNode[] nodes;
            var ready = false;
            while (true)
            {
                nodes = (await native.SnapshotAsync()).Descendants().ToArray();
                if (nodes.Any(node =>
                        node.Name is "Resume saved game" or "Start story" or "Start a new game" or "Current passage"))
                {
                    ready = true;
                    break;
                }
                if (timer.Elapsed >= TimeSpan.FromSeconds(15))
                {
                    break;
                }

                await Task.Delay(100);
            }

            if (!ready)
            {
                throw new Xunit.Sdk.XunitException("Timed out waiting for the uploaded story to become playable.");
            }

            var hasResume = nodes.Any(node => node.Role == "push button" && node.Name == "Resume saved game");
            if (resumeAutosave && !hasResume)
            {
                throw new Xunit.Sdk.XunitException("Expected an autosave resume prompt after uploading the story.");
            }
            if (hasResume)
            {
                await Driver.ClickAsync(resumeAutosave ? "Resume saved game" : "Start a new game");
            }
            else if (!resumeAutosave && nodes.Any(node => node.Role == "push button" && node.Name == "Start a new game"))
            {
                await Driver.ClickAsync("Start a new game");
            }

            return;
        }

        await Page.WaitForFunctionAsync("""
            () => {
                const visible = element => element !== null && element.checkVisibility();
                if (visible(document.querySelector('.tw-library'))) return false;
                const resume = document.querySelector('[aria-labelledby^="tw-resume-heading-"]');
                const passage = document.querySelector('[aria-label="Current passage"]');
                const buttons = Array.from(document.querySelectorAll('button')).filter(visible)
                    .map(button => button.textContent.trim());
                return visible(resume) || visible(passage) ||
                    buttons.includes('Start story') || buttons.includes('Start a new game');
            }
            """, null, new() { Timeout = 15_000 });

        var resumeButton = Page.GetByRole(AriaRole.Button, new() { Name = "Resume saved game", Exact = true });
        var hasResumePrompt = await resumeButton.IsVisibleAsync();
        if (resumeAutosave && !hasResumePrompt)
        {
            throw new Xunit.Sdk.XunitException("Expected an autosave resume prompt after uploading the story.");
        }
        if (hasResumePrompt)
        {
            await Page.GetByRole(AriaRole.Button, new()
            {
                Name = resumeAutosave ? "Resume saved game" : "Start a new game",
                Exact = true,
            }).ClickAsync();
        }
        else if (!resumeAutosave)
        {
            var startNew = Page.GetByRole(AriaRole.Button, new() { Name = "Start a new game", Exact = true });
            if (await startNew.IsVisibleAsync())
            {
                await startNew.ClickAsync();
            }
        }
    }

    protected async Task Choose(string label) =>
        await Driver.ChooseAsync(label);

    /// <summary>Writes raw save bytes to the browser save store. Saves are binary, so they cross into the page as base64.</summary>
    protected async Task WriteBrowserSaveAsync(string storyId, string slot, byte[] bytes, bool overwrite = false) =>
        await Page.EvaluateAsync("""
            async ({storyId, slot, base64, overwrite, maxSaveBytes}) => {
                const module = await import('./_content/Talewright.Player/Saves/IndexedDbSaveStore.js');
                module.configure(maxSaveBytes);
                await module.write(storyId, slot, Uint8Array.from(atob(base64), c => c.charCodeAt(0)), overwrite);
            }
            """, new { storyId, slot, base64 = Convert.ToBase64String(bytes), overwrite, maxSaveBytes = StoryHistory.MaxSaveBytes });

    protected async Task<byte[]> ReadBrowserSaveAsync(string storyId, string slot) =>
        Convert.FromBase64String(await Page.EvaluateAsync<string>("""
            async ({storyId, slot, maxSaveBytes}) => {
                const module = await import('./_content/Talewright.Player/Saves/IndexedDbSaveStore.js');
                module.configure(maxSaveBytes);
                const bytes = await module.read(storyId, slot);
                let text = '';
                for (let i = 0; i < bytes.length; i += 0x8000) {
                    text += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
                }
                return btoa(text);
            }
            """, new { storyId, slot, maxSaveBytes = StoryHistory.MaxSaveBytes }));

    internal static bool IsReloadCancellation(bool reloading, string resourceType, string url, string? failure) =>
        reloading && resourceType == "image" && url.StartsWith("blob:", StringComparison.Ordinal)
        && failure == "Load request cancelled";

    // A document keeps issuing requests (e.g. lazy module imports) until its replacement commits;
    // the browser then cancels them. Only those cancellations are expected, not other failures.
    internal static bool IsReplacedDocumentCancellation(bool navigationRequest, bool documentReplaced, string? failure) =>
        !navigationRequest && documentReplaced
        && failure is "Load request cancelled" or "net::ERR_ABORTED" or "NS_BINDING_ABORTED";

    // Browsers report deferred resize notifications as an error event, but the notifications
    // are still delivered on the next frame. The toolbar already defers its layout writes.
    internal static bool IsResizeObserverLoopNotice(string error) =>
        error is "ResizeObserver loop completed with undelivered notifications."
            or ": ResizeObserver loop completed with undelivered notifications.";

    protected async Task ReloadAsync()
    {
        // WebKit can cancel document-owned Blob image requests during an intentional reload.
        _reloading = true;
        try
        {
            await Page.ReloadAsync();
        }
        finally
        {
            _reloading = false;
        }
        if (StartsInLibrary)
        {
            await WaitForLibraryAsync();
        }
    }

    protected async Task Library()
    {
        if ((await Driver.ObserveAsync()).PassageVisible)
        {
            await Driver.ClickAsync("More actions");
        }
        await Driver.ClickAsync("Library");
    }

    protected async Task Restart()
    {
        await Driver.ClickAsync("More actions");
        await Driver.ClickAsync("Restart");
        await Driver.ClickAsync("Restart story");
    }

    protected async Task AssertLibraryUnavailable(bool duringCreation = false)
    {
        var playing = (await Driver.ObserveAsync()).PassageVisible;
        if (playing)
        {
            await Driver.ClickAsync("More actions");
        }
        if (Driver is NativePlayerDriver native)
        {
            var timer = Stopwatch.StartNew();
            var snapshot = await native.SnapshotAsync();
            while (duringCreation && !snapshot.Descendants().Any(node =>
                node.Role == "push button" && node.Name == "Start story") &&
                timer.Elapsed < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(100);
                snapshot = await native.SnapshotAsync();
            }
            if (duringCreation)
            {
                Assert.Contains(snapshot.Descendants(), node =>
                    node.Role == "push button" && node.Name == "Start story");
            }
            Assert.DoesNotContain(snapshot.Descendants(), node =>
                node.Name is "Library" or "Story archive");
        }
        else
        {
            if (duringCreation)
            {
                await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Start story", Exact = true })).ToBeVisibleAsync();
            }
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Library", Exact = true })).ToHaveCountAsync(0);
            await Expect(Page.GetByLabel("Story archive")).ToHaveCountAsync(0);
            await Expect(Page.Locator(".tw-library")).ToHaveCountAsync(0);
        }
        if (playing)
        {
            await Driver.PressAsync("Escape");
        }
    }

    protected async Task Observe(PlayerStep step, bool newlyPresented = false)
    {
        await AssertState(state =>
        {
            Assert.True(state.PassageVisible, "Current passage is visible.");
            Assert.Contains(step.Contains, newlyPresented ? state.NewPassages : state.Passage);
            if (step.Choices is not null)
            {
                Assert.Equal(step.Choices, state.Choices);
            }

            foreach (var text in step.Sheet ?? [])
            {
                Assert.Contains(text, state.Sheet);
            }

            if (step.Ended)
            {
                Assert.True(state.Ended, "The ended story offers Play again.");
                Assert.Contains("THE END", state.Transcript.ToUpperInvariant());
            }
        });
    }

    protected async Task AssertState(Action<PlayerObservation> assertion, TimeSpan? timeout = null)
    {
        var timer = Stopwatch.StartNew();
        var maximumWait = timeout ?? TimeSpan.FromSeconds(15);
        while (true)
        {
            var state = await Driver.ObserveAsync();
            try
            {
                assertion(state);
                return;
            }
            catch (Xunit.Sdk.XunitException) when (timer.Elapsed < maximumWait)
            {
                await Task.Delay(100);
            }
        }
    }

    // Re-resolves the locator on every attempt, so a re-rendered element cannot leave the wait pinned to a detached node.
    protected static async Task WaitForElement(ILocator locator, string predicate, float timeout = 10_000)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            var remaining = timeout - (float)timer.Elapsed.TotalMilliseconds;
            if (remaining <= 0)
            {
                throw new TimeoutException($"{locator} did not satisfy '{predicate}' within {timeout}ms.");
            }

            try
            {
                if (await locator.EvaluateAsync<bool>(predicate, null, new() { Timeout = remaining }))
                {
                    return;
                }
            }
            catch (PlaywrightException) when (timer.Elapsed.TotalMilliseconds < timeout)
            {
            }

            await Task.Delay(50);
        }
    }

    public virtual async Task DisposeAsync()
    {
        if (Driver is not null)
        {
            await Driver.DisposeAsync();
        }

        if (Context is null)
        {
            return;
        }

        try
        {
            // Negative tests can shorten action deadlines; evidence capture uses the normal budget.
            Context.SetDefaultTimeout(10_000);
            if (Page is not null && !Page.IsClosed)
            {
                await Page.ScreenshotAsync(new() { Path = Path.Combine(_artifacts, "page.png"), FullPage = false });
                await File.WriteAllTextAsync(Path.Combine(_artifacts, "page.html"), await Page.ContentAsync());
                if (await Page.Locator("#blazor-error-ui").IsVisibleAsync())
                {
                    _errors.Add("The Blazor error banner is visible.");
                }
            }

            await File.WriteAllLinesAsync(Path.Combine(_artifacts, "errors.txt"), _errors);
            await Context.Tracing.StopAsync(new() { Path = Path.Combine(_artifacts, "trace.zip") });
        }
        finally
        {
            await Context.CloseAsync();
        }

        foreach (var (message, count) in _expectedConsoleErrors)
        {
            _errors.Add($"Expected {count} console error(s) containing '{message}'.");
        }
        Assert.Empty(_errors);
    }
}
