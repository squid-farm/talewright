using System.Text;
using Talewright.Player.Library;
using Talewright.Talemark.Compilation;

namespace Talewright.Player.E2E.Tests;

public sealed class StoryLibraryYamlTests
{
    [Fact]
    public Task Library_listing_reports_an_alias_bomb()
    {
        var manifest = new StringBuilder(
              """
              game:
                id: unsafe
                title: Unsafe
                start: start
              payload: &a0 [value]
              """);

        manifest.AppendLine();
        for (var level = 1; level <= 40; level++)
            manifest.AppendLine($"level{level}: &a{level} [*a{level - 1}, *a{level - 1}]");

        return AssertListingDiagnostic(manifest.ToString(), "anchor");
    }

    [Fact]
    public Task Library_listing_reports_excessive_nesting()
    {
        var manifest = new StringBuilder(
            """
            game:
              id: unsafe
              title: Unsafe
              start: start
            deep:
            """);
        manifest.AppendLine();
        for (var level = 0; level < 64; level++)
            manifest.Append(' ', level * 2).AppendLine("-");

        return AssertListingDiagnostic(manifest.ToString(), "nesting");
    }

    private static async Task AssertListingDiagnostic(string manifest, string expectedMessage)
    {
        var path = Path.Combine(Path.GetTempPath(), $"talewright-yaml-listing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(path, StorySource.ManifestFileName), manifest);

            var entry = Assert.Single(await new FileSystemStoryLibrary([path]).ListAsync());

            Assert.Contains("unreadable:", entry.Title);
            Assert.Contains($"{StorySource.ManifestFileName}:", entry.Title);
            Assert.Contains(expectedMessage, entry.Title, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
