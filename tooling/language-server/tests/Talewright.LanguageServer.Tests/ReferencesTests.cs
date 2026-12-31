using System.Text.Json;
using Talewright.Talemark.Compilation;

namespace Talewright.LanguageServer.Tests;

public sealed partial class ServerTests
{
    [Fact]
    public async Task References_include_variables_used_as_item_quantities()
    {
        await using var client = new Client();
        File.AppendAllText(client.PathOf(StorySource.ManifestFileName), "items: {rope: Rope}\nvars: {price: 2}\n");
        const string tale = "=== start\n@requires player has rope var:price\n-> END\n";
        File.WriteAllText(client.PathOf("start.tale"), tale);
        await client.Initialize();
        await client.Open("start.tale", tale, 1);

        var locations = Locations(await References(client, "start.tale", 1, 31, false));
        Assert.Equal(new[] { (client.UriOf("start.tale"), 1, 30, 35) }, locations);
    }

    [Fact]
    public async Task References_resolve_a_character_reference_owner_as_a_same_named_scene()
    {
        await using var client = new Client();
        const string manifest = """
            game: { id: rename, title: Rename, start: start }
            characters:
              player: { first-name: Ada }
              shared: { first-name: Shared }
            """;
        const string tale = """
            === start
            {shared:strength}
            -> END
            === shared
            -> END
            """;
        File.WriteAllText(client.PathOf(StorySource.ManifestFileName), manifest);
        File.WriteAllText(client.PathOf("start.tale"), tale);
        await client.Initialize();
        await client.Open(StorySource.ManifestFileName, manifest, 1);
        await client.Open("start.tale", tale, 1);

        var characterLine = Array.FindIndex(manifest.Split('\n'), line => line.StartsWith("  shared:", StringComparison.Ordinal));
        Assert.Empty(Locations(await References(client, StorySource.ManifestFileName, characterLine, 2, false)));
        Assert.Equal(new[] { (client.UriOf("start.tale"), 1, 1, 7) },
            Locations(await References(client, "start.tale", 3, 4, false)));
    }

    private const string ReferencesStart = "=== start\n{if flag:lit}Lit.{/if}\n-> next\n";
    private const string ReferencesNext = "=== next\n{if flag:lit}Again.{/if}\n-> END\n";

    private static Task<JsonElement> References(Client client, string name, int line, int character, bool includeDeclaration) =>
        client.Request("textDocument/references", new
        {
            textDocument = new { uri = client.UriOf(name) },
            position = new { line, character },
            context = new { includeDeclaration }
        });

    private static (string Uri, int Line, int Start, int End)[] Locations(JsonElement response) =>
        response.GetProperty("result").EnumerateArray().Select(location =>
        {
            var range = location.GetProperty("range");
            Assert.Equal(range.GetProperty("start").GetProperty("line").GetInt32(), range.GetProperty("end").GetProperty("line").GetInt32());
            return (location.GetProperty("uri").GetString()!, range.GetProperty("start").GetProperty("line").GetInt32(),
                range.GetProperty("start").GetProperty("character").GetInt32(), range.GetProperty("end").GetProperty("character").GetInt32());
        }).ToArray();

    [Fact]
    public async Task References_from_tale_and_manifest_documents_honor_include_declaration()
    {
        await using var client = new Client();
        File.AppendAllText(client.PathOf(StorySource.ManifestFileName), "flags: [lit]\n");
        File.WriteAllText(client.PathOf("start.tale"), ReferencesStart);
        File.WriteAllText(client.PathOf("next.tale"), ReferencesNext);
        var initialized = await client.Initialize();
        Assert.True(initialized.GetProperty("result").GetProperty("capabilities").GetProperty("referencesProvider").GetBoolean());
        await client.Open("start.tale", ReferencesStart, 1);

        var manifestLine = File.ReadAllLines(client.PathOf(StorySource.ManifestFileName)).Length - 1;
        var uses = new[] { (client.UriOf("next.tale"), 1, 9, 12), (client.UriOf("start.tale"), 1, 9, 12) };
        var declaration = (client.UriOf(StorySource.ManifestFileName), manifestLine, 8, 11);
        Assert.Equal(uses.OrderBy(use => use.Item1, StringComparer.Ordinal), Locations(await References(client, "start.tale", 1, 9, false)));
        Assert.Equal(uses.Append(declaration).OrderBy(use => use.Item1, StringComparer.Ordinal),
            Locations(await References(client, "start.tale", 1, 9, true)));

        await client.Open(StorySource.ManifestFileName, File.ReadAllText(client.PathOf(StorySource.ManifestFileName)), 1);
        Assert.Equal(uses.OrderBy(use => use.Item1, StringComparer.Ordinal),
            Locations(await References(client, StorySource.ManifestFileName, manifestLine, 9, false)));

        var scene = Locations(await References(client, "start.tale", 2, 4, true));
        Assert.Equal(new[] { (client.UriOf("next.tale"), 0, 4, 8), (client.UriOf("start.tale"), 2, 3, 7) }, scene);
        Assert.Empty(Locations(await References(client, "start.tale", 1, 15, true)));
    }

    [Fact]
    public async Task References_use_unsaved_text_from_other_open_documents()
    {
        await using var client = new Client();
        File.AppendAllText(client.PathOf(StorySource.ManifestFileName), "flags: [lit]\n");
        File.WriteAllText(client.PathOf("start.tale"), ReferencesStart);
        File.WriteAllText(client.PathOf("next.tale"), ReferencesNext);
        await client.Initialize();
        await client.Open("start.tale", ReferencesStart, 1);
        await client.Open("next.tale", ReferencesNext, 1);
        await client.Change("next.tale", "=== next\n\n{if flag:lit}Again.{/if} {if flag:lit}More.{/if}\n-> END\n", 2);

        Assert.Equal(new[]
            {
                (client.UriOf("next.tale"), 2, 9, 12),
                (client.UriOf("next.tale"), 2, 34, 37),
                (client.UriOf("start.tale"), 1, 9, 12)
            },
            Locations(await References(client, "start.tale", 1, 9, false)));
        Assert.Equal(ReferencesNext, File.ReadAllText(client.PathOf("next.tale")));
    }

    [Fact]
    public async Task References_never_cross_into_another_story_with_the_same_names()
    {
        var secondRoot = Path.Combine(Path.GetTempPath(), $"talewright-lsp-references-{Guid.NewGuid():N}");
        Directory.CreateDirectory(secondRoot);
        try
        {
            File.WriteAllText(Path.Combine(secondRoot, StorySource.ManifestFileName), Manifest + "flags: [lit]\n");
            File.WriteAllText(Path.Combine(secondRoot, "start.tale"), ReferencesStart);
            File.WriteAllText(Path.Combine(secondRoot, "next.tale"), ReferencesNext);

            await using var client = new Client();
            File.AppendAllText(client.PathOf(StorySource.ManifestFileName), "flags: [lit]\n");
            File.WriteAllText(client.PathOf("start.tale"), ReferencesStart);
            File.WriteAllText(client.PathOf("next.tale"), ReferencesNext);
            var folders = new[]
            {
                new { uri = new Uri(client.Root).AbsoluteUri, name = "first" },
                new { uri = new Uri(secondRoot).AbsoluteUri, name = "second" }
            };
            await client.Initialize(includeRoot: false, workspaceFolders: folders);
            var secondStart = new Uri(Path.Combine(secondRoot, "start.tale")).AbsoluteUri;
            await client.Send("textDocument/didOpen", new
            {
                textDocument = new { uri = secondStart, languageId = "tale", version = 1, text = ReferencesStart }
            });
            await client.Open("start.tale", ReferencesStart, 1);

            var first = Locations(await References(client, "start.tale", 1, 9, true));
            Assert.Equal(3, first.Length);
            Assert.All(first, location => Assert.StartsWith(new Uri(client.Root).AbsoluteUri + "/", location.Uri));

            var second = Locations(await client.Request("textDocument/references", new
            {
                textDocument = new { uri = secondStart },
                position = new { line = 1, character = 9 },
                context = new { includeDeclaration = true }
            }));
            Assert.Equal(3, second.Length);
            Assert.All(second, location => Assert.StartsWith(new Uri(secondRoot).AbsoluteUri + "/", location.Uri));
        }
        finally
        {
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Reusable_names_support_cross_file_navigation_and_authored_references()
    {
        await using var client = new Client();
        File.AppendAllText(client.PathOf(StorySource.ManifestFileName), "flags: [ready]\n");
        const string start = """
            === start
            {fragment passages.root}
            {fragment passages.root}
            {partial effects.pulse}
            {partial effects.pulse}
            {fragment effects.pulse}
            {partial passages.leaf}
            -> END
            """;
        const string reusable = """
            === passages.root
            @fragment
            {fragment passages.leaf}
            === passages.leaf
            @fragment
            Leaf.
            === effects.pulse
            @partial
            ~ set flag:ready
            """;
        File.WriteAllText(client.PathOf("start.tale"), start);
        File.WriteAllText(client.PathOf("reusable.tale"), reusable);
        await client.Initialize();
        await client.Open("start.tale", start, 1);
        await client.Open("reusable.tale", reusable, 1);
        await client.EnsureAnalyzed("start.tale");

        var fragmentHover = Text(await Hover(client, "start.tale", $"=== start\n{{fragment passa|ges.root}}"));
        Assert.Contains("Fragment", fragmentHover);
        var fragmentDefinition = (await Definition(client, "start.tale", 1, 11)).GetProperty("result");
        Assert.Equal(client.UriOf("reusable.tale"), fragmentDefinition.GetProperty("uri").GetString());
        Assert.Equal(0, fragmentDefinition.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
        Assert.Equal(4, fragmentDefinition.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());

        var partialHover = Text(await Hover(client, "start.tale",
            $"=== start\n{{fragment passages.root}}\n{{fragment passages.root}}\n{{partial effects.pul|se}}"));
        Assert.Contains("Partial", partialHover);
        var partialDefinition = (await Definition(client, "start.tale", 3, 10)).GetProperty("result");
        Assert.Equal(client.UriOf("reusable.tale"), partialDefinition.GetProperty("uri").GetString());
        Assert.Equal(6, partialDefinition.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
        Assert.Equal(4, partialDefinition.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());

        Assert.Equal(JsonValueKind.Null,
            (await Definition(client, "start.tale", 5, 11)).GetProperty("result").ValueKind);
        Assert.Equal(JsonValueKind.Null,
            (await Definition(client, "start.tale", 6, 10)).GetProperty("result").ValueKind);

        var rootDeclarationOnly = Locations(await References(client, "reusable.tale", 0, 5, false));
        var rootDeclarationIncluded = Locations(await References(client, "reusable.tale", 0, 5, true));
        var rootFromUse = Locations(await References(client, "start.tale", 1, 11, false));
        var rootFromUseIncluded = Locations(await References(client, "start.tale", 1, 11, true));
        Assert.Equal(2, rootDeclarationOnly.Length);
        Assert.Equal(3, rootDeclarationIncluded.Length);
        Assert.Equal(rootDeclarationOnly, rootFromUse);
        Assert.Equal(rootDeclarationIncluded, rootFromUseIncluded);

        var pulseFromDeclaration = Locations(await References(client, "reusable.tale", 6, 5, false));
        var pulseFromDeclarationIncluded = Locations(await References(client, "reusable.tale", 6, 5, true));
        var pulseFromUse = Locations(await References(client, "start.tale", 3, 10, true));
        Assert.Equal(2, pulseFromDeclaration.Length);
        Assert.Equal(3, pulseFromDeclarationIncluded.Length);
        Assert.Equal(pulseFromDeclaration, Locations(await References(client, "start.tale", 3, 10, false)));
        Assert.Equal(3, pulseFromUse.Length);

        var leafReferences = Locations(await References(client, "reusable.tale", 3, 5, false));
        Assert.Single(leafReferences);
        Assert.Equal(client.UriOf("reusable.tale"), leafReferences[0].Uri);
        Assert.Equal(2, leafReferences[0].Line);
    }
}
