using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Talewright.Core;
using Talewright.Core.Identity;
using Talewright.Core.State;
using Talewright.Core.World;
using Talewright.Player.Components;
using Talewright.Player.Preferences;
using Talewright.Talemark.Model;
using Talewright.Testing;

namespace Talewright.Player.E2E.Tests;

public sealed class PlayerSheetRenderTests
{
    [Fact]
    public async Task Story_without_sheet_sections_omits_sheet_and_uses_full_transcript_layout()
    {
        var story = TestStories.NoStats.Compile();
        Assert.Equal(CharacterSheetVisibility.Shown, story.CharacterSheet);
        Assert.Empty(story.World.Ruleset.Stats);
        Assert.Empty(story.World.Items);
        Assert.Empty(story.World.Factions);

        var html = await RenderPlayerAsync(story);

        Assert.DoesNotContain("aria-label=\"Character sheet\"", html);
        Assert.Contains("class=\"tw-columns tw-columns--full\"", html);
        Assert.Contains("class=\"tw-transcript\"", html);
        Assert.Contains("A story without statistics.", html);
    }

    [Fact]
    public async Task Story_with_items_only_shows_inventory_even_when_empty()
    {
        var manifest = new ManifestFaker("items-only", "Items Only", "start", seed: 42)
        {
            BaseRuleset = "none",
            Randomness = "off",
        };
        manifest.Character("player", "Alex", pronouns: "they");
        manifest.Item("token", "Test token");
        var story = new StoryFixture("items-only", manifest.Build(), """
            === start
            A story with declared items.
            -> END
            """).Compile();
        Assert.Equal(CharacterSheetVisibility.Shown, story.CharacterSheet);
        Assert.Empty(story.World.Ruleset.Stats);
        Assert.Single(story.World.Items);
        Assert.Empty(story.World.Factions);

        var html = await RenderPlayerAsync(story);
        var sheetStart = html.IndexOf("<aside class=\"tw-sheet\"", StringComparison.Ordinal);
        var sheetEnd = html.IndexOf("</aside>", sheetStart, StringComparison.Ordinal);
        Assert.True(sheetStart >= 0 && sheetEnd > sheetStart, html);
        var sheet = html[sheetStart..(sheetEnd + "</aside>".Length)];

        Assert.DoesNotContain("<h2>", sheet);
        Assert.Contains("<h3>Inventory</h3>", sheet);
        Assert.Contains("<p class=\"tw-empty\">Nothing.</p>", sheet);
        Assert.Single(Regex.Matches(sheet, "<h3>").Cast<Match>());
        Assert.DoesNotContain("tw-columns--full", html);
    }

    [Fact]
    public async Task Fractional_inventory_is_shown_even_below_one()
    {
        var story = new StoryFixture("fractional-inventory", """
            game: { id: fractional-inventory, title: Inventory, talemark: 2, start: start }
            items: { coin: { name: Credits, divisible: true } }
            characters: { player: { first-name: Alex, inventory: { coin: .25 } } }
            """, """
            === start
            ~ give player coin .25
            * [Stay] -> start
            """).Compile();
        var sheet = SheetHtml(await RenderPlayerAsync(story));
        Assert.Contains("Credits", sheet);
        Assert.Contains("0.5", sheet);
        Assert.DoesNotContain("Nothing.", sheet);
    }

    [Fact]
    public async Task Divisible_item_sheet_uses_its_held_name_and_fractional_tally()
    {
        var story = new StoryFixture("named-divisible-item", """
            game: { id: named-divisible-item, title: Inventory, talemark: 2, start: start }
            items: { water: { name: water, divisible: true } }
            characters: { player: { first-name: Alex } }
            """, "=== start\n* [Stay] -> start").Compile();
        var water = new ItemId("water");
        var state = new EventLog(story.World, 42);
        state.AppendRange(StateChanges.GiveItem(state.State, EntityId.Player, water,
            ExactNumber.FromFraction(5, 2)));
        state.AppendRange(StateChanges.SetItemName(state.State, EntityId.Player, water, "murky water"));

        var inventoryItems = Regex.Matches(
                SheetHtml(await RenderSheetAsync(story, state.State, EntityId.Player)), "<li>(.*?)</li>")
            .Select(match => System.Net.WebUtility.HtmlDecode(match.Groups[1].Value)).ToArray();

        Assert.Equal(["murky water ×2.5"], inventoryItems);
    }

    [Fact]
    public async Task Talemark_2_non_divisible_groups_show_their_held_names_separately()
    {
        var story = new StoryFixture("named-item-groups", """
            game: { id: named-item-groups, title: Named item groups, talemark: 2, start: start }
            items: { bottle: { name: glass bottle } }
            characters: { player: { first-name: Alex } }
            """, "=== start\n* [Stay] -> start").Compile();
        var bottle = new ItemId("bottle");
        var state = new EventLog(story.World, 42);
        state.AppendRange(StateChanges.GiveItem(state.State, EntityId.Player, bottle, 3));
        state.AppendRange(StateChanges.SetItemName(state.State, EntityId.Player, bottle, "glass bottle (75% full)"));

        var inventoryItems = Regex.Matches(SheetHtml(await RenderSheetAsync(story, state.State, EntityId.Player)), "<li>(.*?)</li>")
            .Select(match => System.Net.WebUtility.HtmlDecode(match.Groups[1].Value)).ToArray();

        Assert.Equal(["glass bottle (75% full)", "glass bottle ×2"], inventoryItems);
    }

    [Fact]
    public async Task Same_named_non_divisible_groups_remain_separate_on_the_sheet()
    {
        var story = new StoryFixture("same-named-item-groups", """
            game: { id: same-named-item-groups, title: Same-named item groups, talemark: 2, start: start }
            items: { bottle: { name: glass bottle, fullness: 100 } }
            characters: { player: { first-name: Alex } }
            """, "=== start\n* [Stay] -> start").Compile();
        var bottle = new ItemId("bottle");
        var state = new EventLog(story.World, 42);
        state.AppendRange(StateChanges.GiveItem(state.State, EntityId.Player, bottle, 3));
        state.AppendRange(StateChanges.SetItemProperty(state.State, EntityId.Player, bottle, "fullness",
            new ItemPropertyValue.Number(ExactNumber.FromInteger(75))));

        var inventoryItems = Regex.Matches(SheetHtml(await RenderSheetAsync(story, state.State, EntityId.Player)), "<li>(.*?)</li>")
            .Select(match => System.Net.WebUtility.HtmlDecode(match.Groups[1].Value)).ToArray();

        Assert.Equal(["glass bottle", "glass bottle ×2"], inventoryItems);
    }

    [Theory]
    [InlineData("player")]
    [InlineData("guide")]
    public async Task Sheet_filters_non_stowable_items_for_each_character(string character)
    {
        var story = new StoryFixture("stowable-items", """
            game: { id: stowable-items, title: Inventory, talemark: 2, start: start }
            items:
              ship: { name: Ebon Hawk, stowable: false }
              hidden-credits: { name: Hidden credits, divisible: true, stowable: false }
              credits: { name: Visible credits, divisible: true }
            characters:
              player: { first-name: Alex, inventory: { ship: 1, hidden-credits: .25, credits: .5 } }
              guide: { first-name: Bea, inventory: { ship: 1, hidden-credits: .25, credits: .5 } }
            """, "=== start\n* [Stay] -> start").Compile();
        var state = new EventLog(story.World, 42).State;
        var html = await RenderSheetAsync(story, state, new EntityId(character));

        Assert.Contains("Visible credits", html);
        Assert.Contains("0.5", html);
        Assert.DoesNotContain("Ebon Hawk", html);
        Assert.DoesNotContain("Hidden credits", html);
    }

    [Theory]
    [InlineData("player")]
    [InlineData("guide")]
    public async Task Only_non_stowable_items_hide_inventory_and_empty_sheet(string character)
    {
        var story = new StoryFixture("hidden-inventory", """
            game: { id: hidden-inventory, title: Inventory, talemark: 2, start: start }
            items: { ship: { name: Ebon Hawk, stowable: false } }
            characters:
              player: { first-name: Alex, inventory: [ship] }
              guide: { first-name: Bea, inventory: [ship] }
            """, "=== start\n* [Stay] -> start").Compile();
        var state = new EventLog(story.World, 42).State;
        var characterId = new EntityId(character);
        Assert.False(CharacterSheet.HasSections(story, state, characterId));
        var html = await RenderPlayerAsync(story);
        Assert.DoesNotContain("aria-label=\"Character sheet\"", html);
        Assert.Contains("tw-columns--full", html);
        Assert.DoesNotContain("<h3>Inventory</h3>", await RenderSheetAsync(story, state, characterId));
    }

    [Fact]
    public async Task Only_non_stowable_items_leave_other_sheet_sections_visible()
    {
        var story = new StoryFixture("hidden-inventory-stats", """
            game: { id: hidden-inventory-stats, title: Inventory, talemark: 2, start: start, ruleset: rpg }
            items: { ship: { name: Ebon Hawk, stowable: false, modifiers: { hp: 2 } } }
            characters: { player: { first-name: Alex, stats: { hp: 10 }, inventory: [ship] } }
            """, "=== start\n* [Stay] -> start").Compile();
        var html = SheetHtml(await RenderPlayerAsync(story));
        Assert.Contains("<h3>Resources</h3>", html);
        Assert.Contains("Base 10", html);
        Assert.DoesNotContain("<h3>Inventory</h3>", html);
        Assert.DoesNotContain("Ebon Hawk", html);
    }

    [Fact]
    public async Task Fractional_resources_and_modifiers_are_shown()
    {
        var story = new StoryFixture("fractional-resource", """
            game: { id: fractional-resource, title: Resource, talemark: 2, start: start, ruleset: rpg }
            items: { charm: { modifiers: { hp: .25 } } }
            characters: { player: { first-name: Alex, stats: { hp: 20 }, inventory: [charm] } }
            """, """
            === start
            ~ player:hp -= 5.25
            * [Stay] -> start
            """).Compile();
        var sheet = SheetHtml(await RenderPlayerAsync(story));
        Assert.Contains("15", sheet);
        Assert.Contains("Base 14.75", sheet);
        Assert.Contains("+0.25", System.Net.WebUtility.HtmlDecode(sheet));
    }

    [Fact]
    public async Task Modifiers_that_round_to_zero_do_not_show_a_sign()
    {
        var story = new StoryFixture("zero-rounded-modifier", """
            game: { id: zero-rounded-modifier, title: Resource, talemark: 2, start: start, ruleset: rpg }
            items: { charm: { modifiers: { hp: .004 } } }
            characters: { player: { first-name: Alex, stats: { hp: 20 }, inventory: [charm] } }
            """, """
            === start
            * [Stay] -> start
            """).Compile();
        var sheet = System.Net.WebUtility.HtmlDecode(SheetHtml(await RenderPlayerAsync(story)));
        Assert.Contains("(0)", sheet);
        Assert.DoesNotContain("+0)", sheet);
        Assert.DoesNotContain("−0)", sheet);
    }

    [Fact]
    public async Task Story_with_existing_sheet_sections_keeps_them_visible()
    {
        var html = await RenderPlayerAsync(TestStories.Gates.Compile());
        var sheetStart = html.IndexOf("<aside class=\"tw-sheet\"", StringComparison.Ordinal);
        var sheetEnd = html.IndexOf("</aside>", sheetStart, StringComparison.Ordinal);
        Assert.True(sheetStart >= 0 && sheetEnd > sheetStart, html);
        var sheet = html[sheetStart..(sheetEnd + "</aside>".Length)];

        Assert.Contains("<h2>Mara Burns</h2>", sheet);
        Assert.Contains("<h3>Attributes</h3>", sheet);
        Assert.Contains("<h3>Inventory</h3>", sheet);
        Assert.Contains("<h3>Standing</h3>", sheet);
        Assert.DoesNotContain("tw-columns--full", html);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(null, "stats,inventory,standing")]
    public async Task Author_can_hide_the_whole_sheet_without_leaving_layout_space(bool? sheet, string? hidden)
    {
        var html = await RenderPlayerAsync(GatesWithSheet(sheet, hidden));

        Assert.DoesNotContain("aria-label=\"Character sheet\"", html);
        Assert.Contains("class=\"tw-columns tw-columns--full\"", html);
        Assert.Contains("class=\"tw-transcript\"", html);
    }

    [Theory]
    [InlineData("stats", "<h2>Mara Burns</h2>", new[] { "Inventory", "Standing" })]
    [InlineData("inventory", "<h2>Mara Burns</h2>", new[] { "Attributes", "Standing" })]
    [InlineData("standing", "<h2>Mara Burns</h2>", new[] { "Attributes", "Inventory" })]
    [InlineData("stats,standing", null, new[] { "Inventory" })]
    public async Task Author_can_hide_individual_sheet_sections(string hidden, string? name, string[] shown)
    {
        var html = await RenderPlayerAsync(GatesWithSheet(null, hidden));
        var sheet = SheetHtml(html);

        if (name is null)
        {
            Assert.DoesNotContain("<h2>", sheet);
        }
        else
        {
            Assert.Contains(name, sheet);
        }
        Assert.Equal(shown, Regex.Matches(sheet, "<h3>([^<]+)</h3>").Select(match => match.Groups[1].Value)
            .Where(heading => heading is "Attributes" or "Inventory" or "Standing"));
        if (hidden.Contains("stats", StringComparison.Ordinal))
        {
            Assert.DoesNotMatch("<h3>(Attributes|Skills|Resources|Progress|Other)</h3>", sheet);
        }
        Assert.DoesNotContain("tw-columns--full", html);
    }

    private static StoryDefinition GatesWithSheet(bool? sheet, string? hidden) =>
        (TestStories.Gates with
        {
            Yaml = TestStories.DefaultManifest(
                characterSheet: sheet,
                characterSheetSections: hidden?.Split(',').ToDictionary(section => section, _ => false)).Build(),
        }).Compile();

    private static string SheetHtml(string html)
    {
        var sheetStart = html.IndexOf("<aside class=\"tw-sheet\"", StringComparison.Ordinal);
        var sheetEnd = html.IndexOf("</aside>", Math.Max(0, sheetStart), StringComparison.Ordinal);
        Assert.True(sheetStart >= 0 && sheetEnd > sheetStart, html);
        return html[sheetStart..(sheetEnd + "</aside>".Length)];
    }

    private static async Task<string> RenderPlayerAsync(StoryDefinition story)
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IJSRuntime, UnusedJsRuntime>()
            .AddSingleton<PlayerPreferencesStore>()
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(StoryPlayer.Story)] = story,
                [nameof(StoryPlayer.AutosaveResumeChecked)] = true,
            });
            var component = await renderer.RenderComponentAsync<StoryPlayer>(parameters);
            return component.ToHtmlString();
        });
    }

    private static async Task<string> RenderSheetAsync(StoryDefinition story, IGameStateView state, EntityId character)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CharacterSheet.Story)] = story,
                [nameof(CharacterSheet.State)] = state,
                [nameof(CharacterSheet.CharacterId)] = character,
            });
            return (await renderer.RenderComponentAsync<CharacterSheet>(parameters)).ToHtmlString();
        });
    }

    private sealed class UnusedJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new InvalidOperationException("Static rendering must not invoke JavaScript.");

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new InvalidOperationException("Static rendering must not invoke JavaScript.");
    }
}
