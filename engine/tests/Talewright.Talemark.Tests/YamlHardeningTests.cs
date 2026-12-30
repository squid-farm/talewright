using System.Text;
using Talewright.Talemark.Compilation;
using Talewright.Talemark.Diagnostics;

namespace Talewright.Talemark.Tests;

public sealed class YamlHardeningTests
{
    private const string Manifest = """
        game:
          id: yaml-hardening
          title: YAML hardening
          start: start
        characters:
          player:
            first-name: Ada
        """;

    [Fact]
    public void Compiler_reports_a_located_diagnostic_for_an_alias_bomb()
    {
        var manifest = new StringBuilder(Manifest);
        manifest.AppendLine();
        manifest.AppendLine("payload: &a0 [value]");
        for (var level = 1; level <= 40; level++)
            manifest.AppendLine($"level{level}: &a{level} [*a{level - 1}, *a{level - 1}]");

        var result = Compile(manifest.ToString());

        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "TW4001");
        Assert.Equal(StorySource.ManifestFileName, diagnostic.Location.File);
        Assert.True(diagnostic.Location.Line > 0);
        Assert.True(diagnostic.Location.Column > 0);
        Assert.Contains("anchor", diagnostic.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Compiler_reports_a_located_diagnostic_for_excessive_nesting()
    {
        var manifest = new StringBuilder(Manifest);
        manifest.AppendLine();
        manifest.AppendLine("deep:");
        for (var level = 0; level < 64; level++)
            manifest.Append(' ', level * 2).AppendLine("-");

        var result = Compile(manifest.ToString());

        var diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "TW4001");
        Assert.Equal(StorySource.ManifestFileName, diagnostic.Location.File);
        Assert.True(diagnostic.Location.Line > 0);
        Assert.True(diagnostic.Location.Column > 0);
        Assert.Contains("nesting", diagnostic.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static CompilationResult Compile(string manifest) => StoryCompiler.Compile(new StorySource(
        new Dictionary<string, string>
        {
            [StorySource.ManifestFileName] = manifest,
            ["main.tale"] = "=== start\n-> END\n",
        }));
}
