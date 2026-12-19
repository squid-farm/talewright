using Talewright.Talemark.Compilation;

namespace Talewright.Talemark.Tests;

public sealed class HeldItemOrderTests
{
    [Fact]
    public void Compiler_preserves_yaml_item_declaration_order()
    {
        var result = StoryCompiler.Compile(new StorySource(new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = """
                game:
                  id: ordered-items
                  title: Ordered items
                  start: start
                characters:
                  player: { first-name: Tester }
                items:
                  rope: Rope
                  apple: Apple
                  sword: Sword
                """,
            ["main.tale"] = "=== start\nReady.\n-> END",
        }));

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(new[] { "rope", "apple", "sword" },
            result.Story!.World.ItemsInDeclarationOrder.Select(item => item.Id.Value));
    }
}
