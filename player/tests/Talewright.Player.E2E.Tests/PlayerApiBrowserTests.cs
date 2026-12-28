using System.Text.Json;
using Microsoft.Playwright;
using Talewright.Testing;
using Xunit.Abstractions;
using static Microsoft.Playwright.Assertions;

namespace Talewright.Player.E2E.Tests;

public sealed class PlayerApiBrowserTests(WebHostFixture host, ITestOutputHelper output) : PlayerTest(host, output)
{
    [Fact]
    [Trait("Host", "Browser")]
    public async Task Browser_api_tracks_transitions_renders_safely_and_resets_on_story_replacement()
    {
        ExpectConsoleErrorOnce("A window.Talewright subscriber failed.");
        await Page.EvaluateAsync("""
            () => {
                const probe = {
                    events: [],
                    api: null,
                    apiGeneration: 0,
                    throwNext: true,
                    attach(api) {
                        if (this.api === api) return;
                        this.api = api;
                        this.apiGeneration++;
                        api.subscribe(() => {
                            if (this.throwNext) {
                                this.throwNext = false;
                                throw new Error("expected probe failure");
                            }
                        });
                        api.subscribe(event => this.events.push({
                            type: event.type,
                            storyId: event.meta?.storyId ?? null,
                            scene: event.meta?.currentScene ?? null,
                            frameScene: event.frame?.scene ?? null,
                            revision: event.meta?.revision ?? null,
                            apiGeneration: this.apiGeneration,
                        }));
                    },
                };
                const defineProperty = Object.defineProperty;
                Object.defineProperty = function (target, property, descriptor) {
                    const result = defineProperty.call(this, target, property, descriptor);
                    if (target === window && property === "Talewright" && descriptor.value) {
                        probe.attach(descriptor.value);
                    }
                    return result;
                };
                probe.restore = () => { Object.defineProperty = defineProperty; };
                window.__twApiProbe = probe;
            }
            """);

        await Upload(TestStories.Linear);
        await Page.WaitForFunctionAsync("""
            () => window.Talewright?.apiVersion === 1 &&
                window.Talewright.getMeta()?.storyId === "player-test" &&
                window.__twApiProbe?.api === window.Talewright
            """);
        var firstEvent = await Page.EvaluateAsync<JsonElement>("""
            () => ({
                meta: window.Talewright.getMeta(),
                events: window.__twApiProbe.events,
            })
            """);
        Assert.Equal("player-test", firstEvent.GetProperty("meta").GetProperty("storyId").GetString());
        var initialEventCount = firstEvent.GetProperty("events").GetArrayLength();
        Assert.Equal(1, initialEventCount);
        Assert.Equal(["start"], firstEvent.GetProperty("events").EnumerateArray()
            .Select(entry => entry.GetProperty("type").GetString()!).ToArray());
        await Expect(Latest).ToContainTextAsync("First passage");

        var contractChecks = await Page.EvaluateAsync<bool[]>("""
            () => {
                const api = window.Talewright;
                const meta = api.getMeta();
                const state = api.getState();
                const frame = api.getFrame();
                try { meta.storyId = "changed"; } catch {}
                try { state.vars.visits.exact = "changed"; } catch {}
                try { frame.scene = "changed"; } catch {}
                return [
                    Object.isFrozen(api),
                    Object.getPrototypeOf(api) === null,
                    api.apiVersion === 1,
                    api.capabilities.invoke === false
                        && api.capabilities.fragments === false && api.capabilities.pluginData === false,
                    Object.isFrozen(api.capabilities),
                    Object.isFrozen(meta) && Object.isFrozen(state)
                        && Object.isFrozen(state.flags) && Object.isFrozen(state.vars.visits)
                        && Object.isFrozen(frame) && Object.isFrozen(frame.choices),
                    api.getMeta().storyId === "player-test"
                        && api.getState().vars.visits.exact === "0" && api.getFrame().scene === "start",
                    api.getCharacter("missing") === null,
                    api.getInventory("player") instanceof Array
                        && api.getInventory("guide") instanceof Array,
                    !("DotNet" in api),
                    !["setFlag", "setVar", "giveItem", "takeItem", "divertTo", "evalTalemark"]
                        .some(name => name in api),
                    Object.keys(api).every(name =>
                        !["invoke", "renderFragment", "getPluginData"].includes(name)),
                ];
            }
            """);
        var contractNames = new[]
        {
            "API frozen", "null prototype", "API version", "capability flags", "frozen capabilities",
            "frozen snapshots", "mutation isolation", "unknown character", "inventories", "no DotNet",
            "no mutation methods", "no future capability methods",
        };
        for (var index = 0; index < contractChecks.Length; index++)
        {
            Assert.True(contractChecks[index], contractNames[index]);
        }

        var initialFrame = await Page.EvaluateAsync<JsonElement>("""
            () => ({
                scene: window.Talewright.getFrame().scene,
                choices: window.Talewright.getFrame().choices.map(choice => choice.text),
                visible: document.querySelector('[aria-label="Current passage"]')?.innerText ?? "",
            })
            """);
        Assert.Equal("start", initialFrame.GetProperty("scene").GetString());
        Assert.Equal(["Walk onward", "Finish early"],
            initialFrame.GetProperty("choices").EnumerateArray().Select(choice => choice.GetString()!).ToArray());
        Assert.Contains("First passage", initialFrame.GetProperty("visible").GetString());

        var rendererIsSafe = await Page.EvaluateAsync<bool>("""
            () => {
                const api = window.Talewright;
                const target = document.createElement("div");
                const payload = '<img src=x onerror="window.__twXss=1">';
                window.__twXss = 0;
                api.renderDocument(target, [
                    { kind: "paragraph", inlines: [
                        { kind: "text", text: payload, style: { strong: true, emphasis: true, code: true } },
                        { kind: "lineBreak" },
                        { kind: "blankLine" },
                        { kind: "media", mediaId: "cover", altText: payload, accessibility: "descriptive",
                          style: { strong: false, emphasis: true, code: false } },
                        { kind: "media", mediaId: "ornament", altText: "ignored", accessibility: "decorative",
                          style: { strong: false, emphasis: false, code: false } },
                    ] },
                    { kind: "blankLine" },
                    { kind: "speech", speakerName: payload, paragraphs: [[
                        { kind: "text", text: "spoken", style: { strong: false, emphasis: false, code: false } }
                    ], [{ kind: "blankLine" }]] },
                    { kind: "note", noteKind: "info", text: payload },
                ]);
                const images = [...target.querySelectorAll("img")];
                return target.querySelector("script, svg, [onerror]") === null
                    && target.querySelector(".tw-paragraph > strong > em > code")?.textContent === payload
                    && target.querySelector(".tw-paragraph > .tw-blank-line") !== null
                    && target.querySelector(".tw-speech .tw-speaker")?.textContent === payload
                    && target.querySelector(".tw-speech .tw-line")?.textContent === "spoken"
                    && target.querySelector(".tw-speech .tw-blank-line") !== null
                    && target.querySelector(".tw-note.tw-note-info[role=status]")?.textContent === payload
                    && images.length === 2
                    && images[0].alt === payload
                    && images[0].dataset.twMediaId === "cover"
                    && images[0].closest(".tw-media")?.classList.contains("tw-media-emphasis")
                    && images[1].alt === ""
                    && images[1].closest(".tw-media")?.getAttribute("aria-hidden") === "true"
                    && window.__twXss === 0;
            }
            """);
        Assert.True(rendererIsSafe);

        await Driver.ClickAsync("Saves");
        await Driver.ClickAsync("Save game");
        await Driver.ClickAsync("Close saves");
        await Choose("Walk onward");
        await WaitForApiEvents(initialEventCount + 1);
        await Expect(Latest).ToContainTextAsync("Second passage text.");
        Assert.Equal("second", await Page.EvaluateAsync<string>("() => window.Talewright.getMeta().currentScene"));
        await Driver.ClickAsync("Back");
        await WaitForApiEvents(initialEventCount + 2);
        await Expect(Latest).ToContainTextAsync("First passage");
        Assert.Equal("start", await Page.EvaluateAsync<string>("() => window.Talewright.getMeta().currentScene"));
        await Driver.ClickAsync("Forward");
        await WaitForApiEvents(initialEventCount + 3);
        await Expect(Latest).ToContainTextAsync("Second passage text.");
        Assert.Equal("second", await Page.EvaluateAsync<string>("() => window.Talewright.getMeta().currentScene"));

        await Driver.ClickAsync("Saves");
        await Driver.ClickAsync("Load My save");
        await Driver.ClickAsync("Load save");
        await WaitForApiEvents(initialEventCount + 4);
        await Expect(Latest).ToContainTextAsync("First passage");
        Assert.Equal("start", await Page.EvaluateAsync<string>("() => window.Talewright.getMeta().currentScene"));

        await Driver.ClickAsync("More actions");
        await Driver.ClickAsync("Restart");
        await Driver.ClickAsync("Restart story");
        await WaitForApiEvents(initialEventCount + 5);
        await Expect(Latest).ToContainTextAsync("First passage");
        Assert.Equal("start", await Page.EvaluateAsync<string>("() => window.Talewright.getMeta().currentScene"));
        await Page.EvaluateAsync("""
            () => {
                window.__twStoppedEvents = [];
                const unsubscribe = window.Talewright.subscribe(event => window.__twStoppedEvents.push(event.type));
                unsubscribe();
            }
            """);
        await Choose("Finish early");
        await WaitForApiEvents(initialEventCount + 6);
        await Expect(Latest).ToContainTextAsync("Finished safely.");
        Assert.True(await Page.EvaluateAsync<bool>("""
            () => window.Talewright.getMeta().isEnded
                && window.Talewright.getFrame().isEnded
                && window.__twStoppedEvents.length === 0
            """));

        var firstStoryEventTypes = await Page.EvaluateAsync<string[]>(
            "() => window.__twApiProbe.events.map(event => event.type)");
        var firstStoryScenes = await Page.EvaluateAsync<string[]>(
            "() => window.__twApiProbe.events.map(event => event.scene ?? '')");
        var firstStoryFrameScenes = await Page.EvaluateAsync<string[]>(
            "() => window.__twApiProbe.events.map(event => event.frameScene ?? '')");
        var firstStoryRevisions = await Page.EvaluateAsync<int[]>(
            "() => window.__twApiProbe.events.map(event => event.revision)");
        var firstStoryEventsJson = await Page.EvaluateAsync<string>(
            "() => JSON.stringify(window.__twApiProbe.events)");
        Assert.True(
            firstStoryEventTypes.SequenceEqual(["start", "frame", "back", "forward", "load", "restart", "end"]),
            $"Observed API events: {firstStoryEventsJson}");
        Assert.Equal(["start", "second", "start", "second", "start", "start", "finish"], firstStoryScenes);
        Assert.Equal(firstStoryScenes, firstStoryFrameScenes);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], firstStoryRevisions);

        await Page.EvaluateAsync("() => { window.__twPreviousApi = window.Talewright; }");
        await Library();
        var replacementId = $"api-replacement-{Guid.NewGuid():N}";
        var replacementManifest = new ManifestFaker(replacementId, "Replacement story", "opening", 42)
        {
            BaseRuleset = "rpg",
        };
        replacementManifest.Character("player", "New", "Hero", pronouns: "they");
        replacementManifest.Flag("fresh-flag");
        replacementManifest.Number("fresh-number", 9);
        replacementManifest.Item("badge", "New badge");
        await Upload(new StoryFixture(replacementId, replacementManifest.Build(), """
            === opening
            @title Replacement opening
            A different story.
            -> END
            """));
        await Page.WaitForFunctionAsync("""
            id => window.Talewright?.getMeta()?.storyId === id &&
                window.__twApiProbe?.events.some(event => event.storyId === id)
            """, replacementId);
        var replacementEventTypes = await Page.EvaluateAsync<string[]>("""
            id => window.__twApiProbe.events.filter(event => event.storyId === id).map(event => event.type)
            """, replacementId);
        var replacementApiGenerations = await Page.EvaluateAsync<int[]>("""
            id => window.__twApiProbe.events.filter(event => event.storyId === id).map(event => event.apiGeneration)
            """, replacementId);
        var replacementRevisions = await Page.EvaluateAsync<int[]>("""
            id => window.__twApiProbe.events.filter(event => event.storyId === id).map(event => event.revision)
            """, replacementId);
        Assert.Equal(["start"], replacementEventTypes);
        Assert.Equal([2], replacementApiGenerations);
        Assert.Equal([1], replacementRevisions);
        Assert.True(await Page.EvaluateAsync<bool>("""
            () => {
                const oldApi = window.__twPreviousApi;
                let subscriptionRejected = false;
                try { oldApi.subscribe(() => {}); } catch { subscriptionRejected = true; }
                return oldApi.getMeta() === null
                    && oldApi.getCharacters().length === 0
                    && Object.isFrozen(oldApi.getCharacters())
                    && oldApi.getCharacter("player") === null
                    && oldApi.getState() === null
                    && oldApi.getFrame() === null
                    && subscriptionRejected;
            }
            """));
        Assert.True(await Page.EvaluateAsync<bool>("""
            () => {
                const api = window.Talewright;
                const state = api.getState();
                return api.getMeta().currentScene === "opening"
                    && state.flags["fresh-flag"] === false
                    && state.vars["fresh-number"].exact === "9"
                    && !("ready" in state.flags)
                    && !("visits" in state.vars)
                    && !("weather" in state.textVars)
                    && api.getInventory("player").length === 0
                    && api.getFrame().scene === "opening";
            }
            """));

        await Page.EvaluateAsync("() => window.__twApiProbe.restore()");
    }

    private Task WaitForApiEvents(int count) =>
        Page.WaitForFunctionAsync("count => window.__twApiProbe.events.length >= count", count);
}
