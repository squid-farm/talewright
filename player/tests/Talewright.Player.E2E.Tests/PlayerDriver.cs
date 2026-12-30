using System.Text.Json;
using Microsoft.Playwright;

namespace Talewright.Player.E2E.Tests;

public static class PlayerTarget
{
    public static string Name { get; } = Environment.GetEnvironmentVariable("TALEWRIGHT_TARGET") ?? "web";
    public static bool IsDesktop => Name == "linux";
}

public sealed record PlayerBounds(double X, double Y, double Width, double Height);

public sealed record PlayerObservation(
    string Passage,
    string Transcript,
    string NewPassages,
    string Sheet,
    string Library,
    string[] Choices,
    bool Ended,
    bool PassageVisible,
    bool PassageFocused,
    bool PassageInWindow,
    bool SheetStacked,
    double WindowWidth,
    string WindowTitle,
    bool TranscriptFullWidth = false);

public interface IPlayerDriver : IAsyncDisposable
{
    Task StartAsync(params string[] paths);
    Task UploadAsync(string name, byte[] content);
    Task OpenBundledAsync();
    Task ClickAsync(string name);
    Task ChooseAsync(string label);
    Task PressAsync(string key);
    Task ResizeAsync(int width, int height);
    Task<PlayerObservation> ObserveAsync();
}

public sealed class BrowserPlayerDriver(IPage page) : IPlayerDriver
{
    public Task StartAsync(params string[] paths)
    {
        if (paths.Length != 0)
        {
            throw new NotSupportedException("Command-line story paths are a desktop-only workflow.");
        }

        return Task.CompletedTask;
    }

    public Task UploadAsync(string name, byte[] content) =>
        page.GetByLabel("Story archive").SetInputFilesAsync(new FilePayload
        {
            Name = name, MimeType = "application/zip", Buffer = content,
        });

    public Task OpenBundledAsync() =>
        page.GetByRole(AriaRole.Button, new() { Name = "The Lost Relic Built-in", Exact = true }).ClickAsync();
    public async Task ClickAsync(string name)
    {
        await WaitUntilReadyAsync($"click \"{name}\"");
        await page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync();
    }

    public Task ChooseAsync(string label) => ChooseAsync(label, passageTimeout: null);

    public async Task ChooseAsync(string label, float? passageTimeout = null, float? mediaTimeout = null)
    {
        var choice = page.GetByRole(AriaRole.List, new() { Name = "Story choices" })
            .GetByRole(AriaRole.Button).Filter(new()
            {
                HasTextRegex = new System.Text.RegularExpressions.Regex(@"^\s*\d+\.\s*" + System.Text.RegularExpressions.Regex.Escape(label) + @"\s*$"),
            });
        var action = $"choose \"{label}\"";
        Func<Task<string>> describe = () => page.EvaluateAsync<string>(ChoiceReadiness, new { label, media = true, diagnose = true });
        if (mediaTimeout is not null)
        {
            // A short media deadline must not also shorten the normal wait for the passage and choice.
            await (await WhenReadyAsync(action, ChoiceReadiness, new { label, media = false, diagnose = false }, describe))
                .DisposeAsync();
        }
        // Readiness, the choice lookup and the current passage are read in one live-DOM pass.
        var previous = await WhenReadyAsync(action, ChoiceReadiness, new { label, media = true, diagnose = false }, describe,
            mediaTimeout);
        try
        {
            await choice.ClickAsync();
            // A completed mouse click does not mean Blazor has rendered the next passage.
            await page.WaitForFunctionAsync("""
                previous => {
                    const transcript = Array.from(document.querySelectorAll('[aria-label="Story transcript"]'))
                        .find(element => element.checkVisibility({ visibilityProperty: true }));
                    const current = transcript?.querySelector('[aria-label="Current passage"]');
                    return current !== null && current !== undefined &&
                        (current !== previous.element || (previous.index !== null &&
                            current.getAttribute('data-tw-passage-index') !== previous.index));
                }
                """, previous, new() { Timeout = passageTimeout });
        }
        finally
        {
            await previous.DisposeAsync();
        }
    }

    // Waits for the choice and for media above it, so a late image cannot move the choice under the
    // pointer. Pending lazy media is scrolled into view because it only loads near the viewport.
    private const string ChoiceReadiness = """
        ({ label, media: waitForMedia, diagnose }) => {
            const visible = element => element !== null && element.checkVisibility({ visibilityProperty: true });
            const transcript = Array.from(document.querySelectorAll('[aria-label="Story transcript"]'))
                .find(visible);
            if (transcript === undefined) return diagnose ? 'there is no visible story transcript' : false;
            const passage = transcript.querySelector('[aria-label="Current passage"]');
            if (!visible(passage)) return diagnose ? 'there is no visible current passage' : false;
            const choice = Array.from(transcript.querySelectorAll('[aria-label="Story choices"] button'))
                .find(button => {
                    const text = button.textContent.trim();
                    return visible(button) && /^\d+\.\s*/.test(text) &&
                        text.replace(/^\d+\.\s*/, '') === label;
                });
            if (choice === undefined) return diagnose ? `there is no "${label}" choice` : false;
            const settled = media => {
                const image = media.querySelector('img');
                const failure = media.querySelector('.tw-media-error [role="status"]');
                return image !== null && (
                    (image.hidden && failure !== null && failure.checkVisibility()) ||
                    (image.currentSrc !== '' && image.complete && image.naturalWidth > 0));
            };
            for (const media of waitForMedia ? transcript?.querySelectorAll('.tw-media') ?? [] : []) {
                if (!media.checkVisibility() || settled(media) ||
                    !(media.compareDocumentPosition(choice) & Node.DOCUMENT_POSITION_FOLLOWING)) continue;
                if (diagnose) return `media above the choice has not settled: ${media.querySelector('img')?.alt || 'image'}`;
                const bounds = media.getBoundingClientRect();
                if (bounds.bottom <= 0 || bounds.top >= innerHeight) media.scrollIntoView({ block: 'nearest' });
                return false;
            }
            return diagnose ? 'ready' : { element: passage, index: passage.getAttribute('data-tw-passage-index') };
        }
        """;

    // The player marks in-flight work with aria-busy; hidden regions such as closed dialogs do not count.
    private const string BusyRegions = """
        () => Array.from(document.querySelectorAll('[aria-busy="true"]'))
            .filter(element => element.checkVisibility({ visibilityProperty: true }))
            .map(element => element.getAttribute('aria-label') || element.getAttribute('class') || element.localName)
        """;

    // Every action and observation waits for the player's readiness contract before touching the page.
    private async Task<IJSHandle> WhenReadyAsync(string action, string script, object? argument = null,
        Func<Task<string>>? describe = null, float? timeout = null)
    {
        try
        {
            return await page.WaitForFunctionAsync($$"""
                argument => ({{BusyRegions}})().length === 0 && ({{script}})(argument)
                """, argument, new() { Timeout = timeout });
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"Could not {action}: {await DescribeUnreadyAsync(describe)}.", ex);
        }
    }

    private async Task WaitUntilReadyAsync(string action) =>
        await (await WhenReadyAsync(action, "() => true")).DisposeAsync();

    private async Task<string> DescribeUnreadyAsync(Func<Task<string>>? describe)
    {
        try
        {
            var busy = await page.EvaluateAsync<string[]>(BusyRegions);
            return busy.Length != 0 ? "the player stayed busy: " + string.Join(", ", busy)
                : describe is null ? "the page did not become ready" : await describe();
        }
        catch (PlaywrightException ex)
        {
            return "the page could not be inspected: " + ex.Message;
        }
    }

    public async Task PressAsync(string key)
    {
        await WaitUntilReadyAsync($"press {key}");
        await page.Keyboard.PressAsync(key);
    }

    public Task ResizeAsync(int width, int height) => page.SetViewportSizeAsync(width, height);

    // One synchronous DOM read, taken only when the player is ready, cannot straddle a Blazor render.
    public async Task<PlayerObservation> ObserveAsync()
    {
        var handle = await WhenReadyAsync("observe the player", ObservationScript);
        var snapshot = await handle.JsonValueAsync<JsonElement>();
        await handle.DisposeAsync();
        return snapshot.Deserialize<PlayerObservation>()
            ?? throw new InvalidDataException("Missing browser observation.");
    }

    private const string ObservationScript = """
        () => {
            const passage = document.querySelector('[aria-label="Current passage"]');
            const transcript = document.querySelector('[aria-label="Story transcript"]');
            const revealedPassage = transcript?.querySelector('[aria-label="New story passage"]');
            const passageAnchors = transcript ? Array.from(transcript.querySelectorAll('.tw-passage-anchor')) : [];
            const firstNewPassage = passageAnchors.indexOf(revealedPassage);
            const sheet = document.querySelector('[aria-label="Character sheet"]');
            const library = document.querySelector('.tw-library');
            const displayed = element => element !== null && element.checkVisibility();
            const active = displayed(transcript);
            const passageBounds = active ? passage?.getBoundingClientRect() : null;
            const transcriptBounds = active ? transcript.getBoundingClientRect() : null;
            const sheetBounds = active ? sheet?.getBoundingClientRect() : null;
            return {
                Passage: active ? passage?.innerText ?? '' : '',
                Transcript: active ? transcript.innerText : '',
                NewPassages: active && firstNewPassage >= 0
                    ? passageAnchors.slice(firstNewPassage).map(anchor => anchor.innerText).join('\n') : '',
                Sheet: active ? sheet?.innerText ?? '' : '',
                Library: displayed(library) ? library.innerText : '',
                Choices: active ? Array.from(document.querySelectorAll('[aria-label="Story choices"] button'),
                    button => button.textContent.trim().replace(/^\d+\.\s*/, '')) : [],
                Ended: active && Array.from(transcript.querySelectorAll('button'))
                    .some(button => button.textContent.trim() === 'Play again' && displayed(button)),
                PassageVisible: active && passage !== null,
                PassageFocused: active && revealedPassage === document.activeElement,
                PassageInWindow: passageBounds != null && passageBounds.top >= 0 &&
                    passageBounds.bottom <= innerHeight,
                SheetStacked: sheetBounds != null && transcriptBounds != null &&
                    sheetBounds.top >= transcriptBounds.bottom - 1,
                TranscriptFullWidth: active && transcript !== null &&
                    getComputedStyle(transcript.parentElement).gridTemplateColumns.split(' ').length === 1,
                WindowWidth: innerWidth,
                WindowTitle: document.title
            };
        }
        """;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
